using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using QuanLyHoSo.Infrastructure.Configuration;
using QuanLyHoSo.Infrastructure.Data;
using QuanLyHoSo.Infrastructure.Logging;
using QuanLyHoSo.Infrastructure.Security;
using QuanLyHoSo.Models;

namespace QuanLyHoSo.Infrastructure.Network
{
    public sealed class LanDataServer
    {
        private static readonly TimeSpan ClientActiveWindow = TimeSpan.FromSeconds(90);
        private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(12);
        private readonly AppDataService _dataService;
        private readonly HttpListener _listener;
        private readonly bool _usePipe;
        private readonly bool _localOnly;
        private Task _pipeLoop;
        private readonly ConcurrentDictionary<string, DateTime> _activeClients = new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, LanSession> _sessions = new ConcurrentDictionary<string, LanSession>(StringComparer.Ordinal);
        private readonly JsonSerializerOptions _jsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };
        private CancellationTokenSource _cancellationTokenSource;

        public LanDataServer(AppDataService dataService, bool localPipeOnly = false)
        {
            _dataService = dataService ?? throw new ArgumentNullException(nameof(dataService));
            var settings = AppPathSettings.Current;
            _usePipe = settings.UsesSmb || settings.AlsoListenOnSmb;
            _localOnly = localPipeOnly;
            if (!settings.UsesSmb)
            {
                _listener = new HttpListener();
                _listener.Prefixes.Add(BuildListenerPrefix(settings.AdminServerUrl));
            }
        }

        public bool IsRunning => _listener?.IsListening == true || _pipeLoop?.IsCompleted == false;

        public int ConnectedClientCount
        {
            get
            {
                if (!IsRunning)
                {
                    return 0;
                }

                var cutoff = DateTime.UtcNow.Subtract(ClientActiveWindow);
                foreach (var client in _activeClients)
                {
                    if (client.Value < cutoff)
                    {
                        _activeClients.TryRemove(client.Key, out _);
                    }
                }

                return _activeClients.Count;
            }
        }

        public void Start()
        {
            if (IsRunning)
            {
                return;
            }

            try
            {
                _cancellationTokenSource = new CancellationTokenSource();
                var token = _cancellationTokenSource.Token;
                _listener?.Start();
                if (_usePipe)
                {
                    var first = LanPipe.Create(true, _localOnly);
                    _pipeLoop = Task.Run(() => ListenPipes(first, token));
                }
                if (_listener != null) _ = Task.Run(() => ListenAsync(token));
                AppLogger.Info("LAN", "StartServer", $"Admin LAN server is listening at {AppPathSettings.Current.AdminServerUrl}.");
            }
            catch (Exception ex)
            {
                Stop();
                AppLogger.Error("LAN", "StartServer", ex, "Cannot start admin LAN server.");
                throw;
            }
        }

        public void Stop()
        {
            if (_cancellationTokenSource == null)
            {
                return;
            }

            try
            {
                _cancellationTokenSource?.Cancel();
                if (_listener?.IsListening == true) _listener.Stop();
                _pipeLoop?.GetAwaiter().GetResult();
                _pipeLoop = null;
                _cancellationTokenSource?.Dispose();
                _cancellationTokenSource = null;
                _activeClients.Clear();
                _sessions.Clear();
                AppLogger.Info("LAN", "StopServer", "Admin LAN server stopped.");
            }
            catch (Exception ex)
            {
                AppLogger.Error("LAN", "StopServer", ex, "Cannot stop admin LAN server.");
                throw;
            }
        }

        private async Task ListenPipes(NamedPipeServerStream pending, CancellationToken stop)
        {
            using var slots = new SemaphoreSlim(16);
            var workers = new System.Collections.Generic.List<Task>();
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await slots.WaitAsync(stop);
                    await pending.WaitForConnectionAsync(stop);
                    var connected = pending;
                    pending = LanPipe.Create(false, _localOnly);
                    workers.RemoveAll(task => task.IsCompleted);
                    workers.Add(Task.Run(async () =>
                    {
                        using (connected)
                        try
                        {
                            await LanPipe.Serve(connected, (route, body, machine, sid) =>
                            {
                                stop.ThrowIfCancellationRequested();
                                if (!string.IsNullOrWhiteSpace(machine) && machine.Length <= 100)
                                    _activeClients[machine] = DateTime.UtcNow;
                                return Dispatch(route, body, sid);
                            }, stop);
                        }
                        catch (Exception ex)
                        {
                            if (!stop.IsCancellationRequested)
                                AppLogger.Warning("LAN", "PipeConnection", "SMB connection closed.", ex);
                        }
                        finally { slots.Release(); }
                    }));
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) { AppLogger.Error("LAN", "ListenPipes", ex, "SMB listener stopped."); }
            finally
            {
                pending.Dispose();
                await Task.WhenAll(workers);
            }
        }

        private static string BuildListenerPrefix(string serverUrl)
        {
            var uri = new Uri((serverUrl ?? "http://localhost:5055").TrimEnd('/'));
            var host = uri.Host == "0.0.0.0" || uri.Host == "*"
                ? "+"
                : uri.Host;
            return $"{uri.Scheme}://{host}:{uri.Port}/";
        }

        private async Task ListenAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && _listener.IsListening)
            {
                try
                {
                    var context = await _listener.GetContextAsync();
                    _ = Task.Run(() => HandleAsync(context), cancellationToken);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (HttpListenerException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    AppLogger.Error("LAN", "Listen", ex, "LAN server listener failed.");
                }
            }
        }

        private async Task HandleAsync(HttpListenerContext context)
        {
            try
            {
                if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteErrorAsync(context, 405, "Only POST is supported.");
                    return;
                }

                var route = context.Request.Url.AbsolutePath.Trim('/').Replace("api/", string.Empty);
                TrackClient(context.Request);
                var result = Dispatch(route, await ReadBodyAsync(context.Request));
                if (string.Equals(route, "settings/update/download", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(route, "settings/backup/download", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(route, "attachments/download", StringComparison.OrdinalIgnoreCase))
                {
                    var contentType = string.Equals(route, "settings/backup/download", StringComparison.OrdinalIgnoreCase)
                        ? string.Equals(Path.GetExtension(result as string), ".db", StringComparison.OrdinalIgnoreCase)
                            ? "application/x-sqlite3"
                            : "application/zip"
                        : string.Equals(route, "attachments/download", StringComparison.OrdinalIgnoreCase)
                            ? "application/octet-stream"
                            : "application/zip";
                    await WriteFileAsync(context, result as string, contentType);
                    return;
                }

                await WriteJsonAsync(context, result);
            }
            catch (UnauthorizedAccessException ex)
            {
                AppLogger.Warning("LAN", "RejectRequest", "LAN request was rejected by authorization.", ex);
                await WriteErrorAsync(context, 401, ex.Message);
            }
            catch (Exception ex)
            {
                AppLogger.Error("LAN", "HandleRequest", ex, "LAN request failed.");
                await WriteErrorAsync(context, 500, ex.Message);
            }
        }

        private void TrackClient(HttpListenerRequest request)
        {
            var clientMachine = request.Headers["X-QuanLyHoSo-Client"]?.Trim();
            if (string.IsNullOrWhiteSpace(clientMachine) || clientMachine.Length > 100)
            {
                return;
            }

            _activeClients[clientMachine] = DateTime.UtcNow;
        }

        private object Dispatch(string route, string body, string sid = null)
        {
            if (string.Equals(route, "health", StringComparison.OrdinalIgnoreCase))
            {
                return new LanHealthResponse
                {
                    Ok = true,
                    Machine = Environment.MachineName,
                    ServerVersion = LanProtocolVersion.Current,
                    RequiredClientVersion = null,
                    IsClientVersionSupported = true
                };
            }

            if (string.Equals(route, "auth/login", StringComparison.OrdinalIgnoreCase))
            {
                var login = ReadData<LoginRequest>(body);
                var authenticatedUser = _dataService.AuthenticateUser(login?.UserName, login?.Password);
                if (authenticatedUser != null)
                {
                    authenticatedUser.SessionToken = CreateSession(authenticatedUser.Id, sid);
                }

                return authenticatedUser;
            }

            var user = ResolveSessionUser(ReadEnvelopeUser(body), sid);
            using (AuthContext.BeginRequestScope(user))
            {
                switch (route)
                {
                    case "catalog/areas":
                        return _dataService.GetAreaNames(ReadData<IncludeAllRequest>(body).IncludeAll);
                    case "catalog/values":
                        var catalog = ReadData<CatalogValuesRequest>(body);
                        return _dataService.GetCatalogValues(catalog.CatalogType, catalog.IncludeAll);
                    case "catalog/processors":
                        return _dataService.GetProcessorNames(ReadData<IncludeAllRequest>(body).IncludeAll);
                    case "settings/catalog-items":
                        var catalogItems = ReadData<CatalogItemsRequest>(body);
                        return _dataService.GetCatalogItems(catalogItems.CatalogType, catalogItems.IncludeInactive);
                    case "settings/catalog-counts":
                        return _dataService.CountCatalogItemsByType();
                    case "settings/catalog/add":
                        var addCatalog = ReadData<SaveCatalogItemRequest>(body);
                        return _dataService.AddCatalogItem(addCatalog.CatalogType, addCatalog.Name);
                    case "settings/catalog/update":
                        var updateCatalog = ReadData<SaveCatalogItemRequest>(body);
                        return _dataService.UpdateCatalogItem(updateCatalog.Id, updateCatalog.Name);
                    case "settings/catalog/delete":
                        return _dataService.DeleteCatalogItem(ReadData<CatalogItemIdRequest>(body).Id);
                    case "settings/catalog/reorder":
                        _dataService.UpdateCatalogItemOrders(ReadData<ReorderCatalogItemsRequest>(body).Items);
                        return true;
                    case "settings/system-logs":
                        return _dataService.GetSystemLogs(ReadData<SystemLogsRequest>(body).Take);
                    case "settings/users":
                        return _dataService.GetUsers();
                    case "settings/users/save":
                        var saveUser = ReadData<SaveUserRequest>(body);
                        return _dataService.SaveUser(saveUser.User, saveUser.Password);
                    case "settings/users/delete":
                        return _dataService.DeleteUser(ReadData<UserIdRequest>(body).UserId);
                    case "settings/users/change-password":
                        var changePassword = ReadData<ChangePasswordRequest>(body);
                        return _dataService.ChangeCurrentUserPassword(changePassword?.CurrentPassword, changePassword?.NewPassword);
                    case "settings/backup/create":
                        return _dataService.CreateBackupFile(ReadData<CreateBackupRequest>(body).FileName);
                    case "settings/backup/download":
                        return _dataService.GetBackupFilePath(ReadData<CreateBackupRequest>(body).FileName);
                    case "settings/backup/restore":
                        var restoreBackup = ReadData<RestoreBackupRequest>(body);
                        return _dataService.RestoreDatabaseFromUpload(restoreBackup.FileName, restoreBackup.Content);
                    case "settings/update/latest":
                        return _dataService.GetInternalUpdatePackageInfo();
                    case "settings/update/overview":
                        return _dataService.GetInternalUpdateOverview();
                    case "settings/update/download":
                        return _dataService.GetInternalUpdatePackagePath(ReadData<InternalUpdateDownloadRequest>(body).FileName);
                    case "settings/update/server/start":
                        _dataService.StartInternalServerUpdate(ReadData<InternalServerUpdateRequest>(body).FileName);
                        return true;
                    case "dashboard/metrics":
                        var metrics = ReadData<DashboardMetricsRequest>(body);
                        return _dataService.GetDashboardMetrics(metrics.FromDate, metrics.ToDate, metrics.PreviousFromDate, metrics.PreviousToDate);
                    case "dashboard/status":
                        var status = ReadData<DateRangeRequest>(body);
                        return _dataService.GetStatusStats(status.FromDate, status.ToDate);
                    case "dashboard/areas":
                        var areas = ReadData<TopAreasRequest>(body);
                        return _dataService.GetTopAreas(areas.Take, areas.FromDate, areas.ToDate);
                    case "dashboard/trend":
                        var trend = ReadData<DateRangeRequest>(body);
                        return _dataService.GetReceivedTrendStats(trend.FromDate, trend.ToDate);
                    case "dashboard/recent":
                        var recent = ReadData<RecentRecordsRequest>(body);
                        return _dataService.GetRecentRecords(recent.Take, recent.FromDate, recent.ToDate, recent.Skip);
                    case "records/list":
                        var list = ReadData<FilteredRecordsRequest>(body);
                        return _dataService.GetFilteredRecords(list.FromDate, list.ToDate, list.Status, list.CaseType, list.Field, list.AreaName, list.ProcessorName, list.SearchText, list.SortOption, list.Take, list.Skip);
                    case "records/count":
                        var count = ReadData<FilteredRecordsRequest>(body);
                        return _dataService.CountFilteredRecords(count.FromDate, count.ToDate, count.Status, count.CaseType, count.Field, count.AreaName, count.ProcessorName, count.SearchText);
                    case "records/export-preview":
                        var export = ReadData<FilteredRecordsRequest>(body);
                        return _dataService.GetExportPreview(export.FromDate, export.ToDate, export.Status, export.CaseType, export.Field, export.AreaName, export.ProcessorName, export.SearchText, export.SortOption, export.Take);
                    case "records/export-count":
                        var exportCount = ReadData<FilteredRecordsRequest>(body);
                        return _dataService.CountExportRecords(exportCount.FromDate, exportCount.ToDate, exportCount.Status, exportCount.CaseType, exportCount.Field, exportCount.AreaName, exportCount.ProcessorName, exportCount.SearchText);
                    case "records/detail":
                        return _dataService.GetRecordForm(ReadData<RecordCodeRequest>(body).RecordCode);
                    case "attachments/download":
                        var attachment = ReadData<AttachmentDownloadRequest>(body);
                        return _dataService.GetAttachmentFilePath(attachment.RecordCode, attachment.FileName);
                    case "attachments/update":
                        var attachmentUpdate = ReadData<AttachmentUpdateRequest>(body);
                        return _dataService.UpdateAttachmentContent(attachmentUpdate.RecordCode, attachmentUpdate.FileName, attachmentUpdate.Content);
                    case "records/next-code":
                        return _dataService.GetNextRecordCode();
                    case "records/similar":
                        var similar = ReadData<SimilarRecordRequest>(body);
                        return _dataService.FindSimilarRecord(similar.Record, similar.DateRangeDays);
                    case "records/sender-history":
                        return _dataService.GetSenderRecords(ReadData<RecordFormDraft>(body));
                    case "records/save-resubmission":
                    case "records/save":
                        var saveRecord = ReadData<SaveRecordFormRequest>(body);
                        return _dataService.SaveRecordForm(saveRecord.Record, saveRecord.OriginalRecordCode);
                    case "records/delete":
                    case "records/trash/move":
                        var deleteRecord = ReadData<RecordCodeRequest>(body);
                        return _dataService.DeleteRecord(deleteRecord.RecordCode, deleteRecord.DeletionBatchId);
                    case "records/trash":
                        return _dataService.GetDeletedRecords();
                    case "records/restore":
                        var restoreRecord = ReadData<RecordCodeRequest>(body);
                        return _dataService.RestoreRecord(restoreRecord.RecordCode, restoreRecord.DeletionBatchId);
                    case "records/trash/delete-permanently":
                        var permanentlyDelete = ReadData<RecordCodeRequest>(body);
                        return _dataService.PermanentlyDeleteRecord(permanentlyDelete.RecordCode, permanentlyDelete.DeletionBatchId);
                    case "records/total":
                        var total = ReadData<DateRangeRequest>(body);
                        return _dataService.CountRecords(total.FromDate, total.ToDate);
                    case "processing/metrics":
                        var processingMetrics = ReadData<DateRangeRequest>(body);
                        return _dataService.GetProcessingQueueMetrics(processingMetrics.FromDate, processingMetrics.ToDate);
                    case "processing/list":
                        var queue = ReadData<ProcessingQueueRequest>(body);
                        return _dataService.GetProcessingQueueRecords(queue.SearchText, queue.Status, queue.AreaName, queue.SeverityLevel, queue.CardFilterKey, queue.Skip, queue.Take, queue.FromDate, queue.ToDate);
                    case "processing/count":
                        var queueCount = ReadData<ProcessingQueueRequest>(body);
                        return _dataService.CountProcessingQueueRecords(queueCount.SearchText, queueCount.Status, queueCount.AreaName, queueCount.SeverityLevel, queueCount.CardFilterKey, queueCount.FromDate, queueCount.ToDate);
                    case "processing/detail":
                        return _dataService.GetProcessingRecordDetail(ReadData<RecordCodeRequest>(body).RecordCode);
                    case "processing/update":
                        var update = ReadData<UpdateProcessingRequest>(body);
                        _dataService.UpdateProcessingRecord(update.RecordCode, update.Status, update.ProcessedAt, update.ProcessorName, update.Content, update.Note, update.TransferAreaName, update.Attachments, update.GenerateInitialResultDocuments, update.DocumentDetails);
                        return true;
                    case "staff/performance":
                        var staffPerformance = ReadData<DateRangeRequest>(body);
                        return _dataService.GetStaffPerformanceRows(staffPerformance.FromDate, staffPerformance.ToDate);
                    case "staff/top-officers":
                        var topOfficersRequest = ReadData<DateRangeRequest>(body);
                        return _dataService.GetTopOfficers(topOfficersRequest.FromDate, topOfficersRequest.ToDate);
                    case "staff/deadlines":
                        var staffDeadlines = ReadData<DateRangeRequest>(body);
                        return _dataService.GetStaffDeadlineStats(staffDeadlines.FromDate, staffDeadlines.ToDate);
                    case "staff/active-records":
                        var staffActiveRecords = ReadData<StaffActiveRecordsRequest>(body);
                        return _dataService.GetStaffActiveRecords(staffActiveRecords.ProcessorName, staffActiveRecords.FromDate, staffActiveRecords.ToDate, staffActiveRecords.Take);
                    case "leadership-notices/latest":
                        var noticeRequest = ReadData<LeadershipNoticeRequest>(body);
                        var notice = _dataService.GetLatestLeadershipNotice(noticeRequest.OfficerName);
                        return new LeadershipNoticeResponse { Message = notice.Message, ReceivedText = notice.ReceivedText };
                    case "leadership-notices/list":
                        var noticeListRequest = ReadData<LeadershipNoticeRequest>(body);
                        return _dataService.GetLeadershipNotices(
                            noticeListRequest.OfficerName,
                            noticeListRequest.Skip,
                            noticeListRequest.Take,
                            noticeListRequest.AdminOnly,
                            noticeListRequest.IncludeAll);
                    case "leadership-notices/mark-read":
                        var markReadRequest = ReadData<MarkLeadershipNoticesReadRequest>(body);
                        _dataService.MarkLeadershipNoticesAsRead(
                            markReadRequest.OfficerName,
                            markReadRequest.NoticeIds,
                            markReadRequest.IncludeAll);
                        return true;
                    case "leadership-notices/save":
                        var saveNotice = ReadData<SaveLeadershipNoticeRequest>(body);
                        _dataService.SaveLeadershipNotice(saveNotice.Scope, saveNotice.TargetName, saveNotice.KpiTarget, saveNotice.Message);
                        return true;
                    case "leadership-kpi/latest":
                        var kpiTargetRequest = ReadData<LeadershipKpiTargetRequest>(body);
                        return new LeadershipKpiTargetResponse { KpiTarget = _dataService.GetLatestLeadershipKpiTarget(kpiTargetRequest.OfficerName) };
                    case "leadership-kpi/save":
                        var saveKpi = ReadData<SaveLeadershipKpiRequest>(body);
                        _dataService.SaveLeadershipKpi(saveKpi.Scope, saveKpi.TargetName, saveKpi.KpiTarget);
                        return true;
                    default:
                        throw new InvalidOperationException($"Unknown LAN API route: {route}");
                }
            }
        }

        private string CreateSession(int userId, string sid)
        {
            RemoveExpiredSessions();
            var tokenBytes = new byte[32];
            using (var random = RandomNumberGenerator.Create())
            {
                random.GetBytes(tokenBytes);
            }

            var token = Convert.ToBase64String(tokenBytes);
            _sessions[token] = new LanSession(userId, DateTime.UtcNow.Add(SessionLifetime), sid);
            return token;
        }

        private AppUser ResolveSessionUser(AppUser claimedUser, string sid)
        {
            if (claimedUser == null ||
                string.IsNullOrWhiteSpace(claimedUser.SessionToken) ||
                !_sessions.TryGetValue(claimedUser.SessionToken, out var session) ||
                session.UserId != claimedUser.Id ||
                session.ExpiresAtUtc <= DateTime.UtcNow)
            {
                if (!string.IsNullOrWhiteSpace(claimedUser?.SessionToken))
                {
                    _sessions.TryRemove(claimedUser.SessionToken, out _);
                }

                throw new UnauthorizedAccessException("Phiên đăng nhập không hợp lệ hoặc đã hết hạn. Vui lòng đăng nhập lại.");
            }

            if (session.Sid != sid)
                throw new UnauthorizedAccessException("Phiên đăng nhập không thuộc kết nối này.");

            var authenticatedUser = _dataService.GetActiveUserForSession(session.UserId);
            if (authenticatedUser == null)
            {
                _sessions.TryRemove(claimedUser.SessionToken, out _);
                throw new UnauthorizedAccessException("Tài khoản không còn hoạt động. Vui lòng đăng nhập lại.");
            }

            authenticatedUser.SessionToken = claimedUser.SessionToken;
            _sessions[claimedUser.SessionToken] = new LanSession(session.UserId, DateTime.UtcNow.Add(SessionLifetime), sid);
            return authenticatedUser;
        }

        private void RemoveExpiredSessions()
        {
            var now = DateTime.UtcNow;
            foreach (var item in _sessions)
            {
                if (item.Value.ExpiresAtUtc <= now)
                {
                    _sessions.TryRemove(item.Key, out _);
                }
            }
        }

        private AppUser ReadEnvelopeUser(string body)
        {
            return JsonSerializer.Deserialize<LanApiEnvelope<JsonElement>>(body, _jsonOptions)?.User;
        }

        private T ReadData<T>(string body)
        {
            var envelope = JsonSerializer.Deserialize<LanApiEnvelope<T>>(body, _jsonOptions);
            return envelope == null ? default : envelope.Data;
        }

        private static async Task<string> ReadBodyAsync(HttpListenerRequest request)
        {
            using var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8);
            return await reader.ReadToEndAsync();
        }

        private async Task WriteJsonAsync(HttpListenerContext context, object value)
        {
            var json = JsonSerializer.Serialize(value, _jsonOptions);
            var bytes = Encoding.UTF8.GetBytes(json);
            context.Response.StatusCode = 200;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
            context.Response.OutputStream.Close();
        }

        private static async Task WriteFileAsync(HttpListenerContext context, string filePath, string contentType)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                await WriteErrorAsync(context, 404, "File was not found.");
                return;
            }

            var fileInfo = new FileInfo(filePath);
            context.Response.StatusCode = 200;
            context.Response.ContentType = contentType;
            context.Response.ContentLength64 = fileInfo.Length;
            context.Response.AddHeader("Content-Disposition", BuildContentDispositionHeader(fileInfo.Name));
            using var fileStream = File.OpenRead(filePath);
            await fileStream.CopyToAsync(context.Response.OutputStream);
            context.Response.OutputStream.Close();
        }

        internal static string BuildContentDispositionHeader(string fileName)
        {
            var safeFileName = Path.GetFileName(fileName ?? string.Empty);
            if (string.IsNullOrWhiteSpace(safeFileName))
            {
                safeFileName = "download";
            }

            var asciiFallback = new StringBuilder(safeFileName.Length);
            foreach (var character in safeFileName)
            {
                asciiFallback.Append(character >= 0x20 && character <= 0x7e && character != '"' && character != '\\'
                    ? character
                    : '_');
            }

            var fallbackName = asciiFallback.ToString();
            var encodedName = Uri.EscapeDataString(safeFileName);
            return $"attachment; filename=\"{fallbackName}\"; filename*=UTF-8''{encodedName}";
        }

        private static async Task WriteErrorAsync(HttpListenerContext context, int statusCode, string message)
        {
            var bytes = Encoding.UTF8.GetBytes(message ?? string.Empty);
            context.Response.StatusCode = statusCode;
            context.Response.ContentType = "text/plain; charset=utf-8";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
            context.Response.OutputStream.Close();
        }

        private sealed class LanSession
        {
            public LanSession(int userId, DateTime expiresAtUtc, string sid)
            {
                Sid = sid;
                UserId = userId;
                ExpiresAtUtc = expiresAtUtc;
            }

            public int UserId { get; }
            public string Sid { get; }
            public DateTime ExpiresAtUtc { get; }
        }
    }
}
