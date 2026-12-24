using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Collections.Specialized;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using QuanLyHoSo.ApplicationServices.Abstractions;
using QuanLyHoSo.Infrastructure.Data;
using QuanLyHoSo.Infrastructure.Logging;
using QuanLyHoSo.Infrastructure.Security;
using QuanLyHoSo.Models;

namespace QuanLyHoSo.ViewModels
{
    public sealed class RecordInputViewModel : ViewModelBase
    {
        private const string DefaultSeverityLevel = "Ít nghiêm trọng";
        private readonly IApplicationDataService _dataService;
        private readonly Action _goBack;
        private string _editingRecordCode;
        private readonly DispatcherTimer _recordCodeCheckTimer;
        private readonly DispatcherTimer _senderHistoryCheckTimer;
        private bool _hasDuplicateRecordCode;
        private string _recordCodeWarning = string.Empty;
        private string _recordCode;
        private RecordFormDraft _originalDraft;
        private RecordFormDraft _pendingDraft;
        private bool _isSenderHistoryOpen;
        private SenderRecordHistory _selectedSenderRecord;
        private string _resubmissionReason = string.Empty;
        private string _senderHistoryError = string.Empty;
        private bool _hasPotentialDuplicate;
        private string _selectedResubmissionOriginalCode;
        private string _selectedResubmissionReason;
        private readonly System.Collections.Generic.Dictionary<string, string> _editableAttachmentPaths = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly RelayCommand _saveAttachmentChangesCommand;
        public ObservableCollection<SenderRecordHistory> SenderRecords { get; } = new ObservableCollection<SenderRecordHistory>();
        public bool IsSenderHistoryOpen { get => _isSenderHistoryOpen; private set => SetProperty(ref _isSenderHistoryOpen, value); }
        public SenderRecordHistory SelectedSenderRecord
        {
            get => _selectedSenderRecord;
            set
            {
                if (!SetProperty(ref _selectedSenderRecord, value)) return;
                OnPropertyChanged(nameof(CanSaveResubmission));
                OnPropertyChanged(nameof(ResubmissionAvailability));
                (SaveResubmissionCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }
        public string ResubmissionReason { get => _resubmissionReason; set => SetProperty(ref _resubmissionReason, value); }
        public string SenderHistoryError { get => _senderHistoryError; private set => SetProperty(ref _senderHistoryError, value); }
        public bool CanSaveResubmission => IsSenderHistoryOpen
            && SelectedSenderRecord != null
            && string.IsNullOrWhiteSpace(SelectedSenderRecord.OriginalRecordCode);
        public string ResubmissionAvailability => SelectedSenderRecord == null ? "Chọn hồ sơ để liên kết gửi lại."
            : !string.IsNullOrEmpty(SelectedSenderRecord.OriginalRecordCode) ? "Đây là hồ sơ gửi lại. Hãy chọn hồ sơ gốc."
            : SelectedSenderRecord.Status != "Đã giải quyết" ? "Hồ sơ gốc chưa giải quyết; có thể lưu gửi lại và tiếp tục xử lý trên hồ sơ gốc."
            : "Có thể lưu gửi lại hồ sơ này. Vui lòng ghi lý do xác nhận.";
        public ICommand CloseSenderHistoryCommand { get; }
        public ICommand SaveResubmissionCommand { get; }

        public RecordInputViewModel(Action goBack = null)
            : this(AppDataService.Instance, goBack)
        {
        }

        public RecordInputViewModel(IApplicationDataService dataService, Action goBack = null)
        {
            _dataService = dataService ?? throw new ArgumentNullException(nameof(dataService));
            _goBack = goBack ?? (() => { });

            _recordCodeCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _recordCodeCheckTimer.Tick += (_, _) =>
            {
                _recordCodeCheckTimer.Stop();
                RefreshRecordCodeDuplicateCheck();
            };
            _senderHistoryCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _senderHistoryCheckTimer.Tick += SenderHistoryCheckTimer_Tick;
            var receiveSourcesTask = Task.Run(() => _dataService.GetCatalogValues("ReceiveSource"));
            var receiverNamesTask = Task.Run(() => _dataService.GetProcessorNames());
            var areasTask = Task.Run(() => _dataService.GetAreaNames());
            var caseTypesTask = Task.Run(() => _dataService.GetCatalogValues("CaseType"));
            var fieldsTask = Task.Run(() => _dataService.GetCatalogValues("Field"));
            var contentGroupsTask = Task.Run(() => _dataService.GetCatalogValues("ContentGroup"));
            var prioritiesTask = Task.Run(() => _dataService.GetCatalogValues("Priority"));
            var handlingMethodsTask = Task.Run(() => _dataService.GetCatalogValues("ExpectedHandlingMethod"));
            Task.WhenAll(receiveSourcesTask, receiverNamesTask, areasTask, caseTypesTask, fieldsTask,
                contentGroupsTask, prioritiesTask, handlingMethodsTask).GetAwaiter().GetResult();

            ReceiveSources = new ObservableCollection<string>(receiveSourcesTask.Result);
            ReceiverNames = new ObservableCollection<string>(receiverNamesTask.Result);
            Areas = AreaSelectionOptions.Build(areasTask.Result, includeGroupRows: true, groupRowsSelectable: false);
            FilteredAreas = AreaSelectionOptions.Filter(Areas, null);
            CaseTypes = new ObservableCollection<string>(caseTypesTask.Result);
            Fields = new ObservableCollection<string>(fieldsTask.Result);
            ContentGroups = new ObservableCollection<string>(contentGroupsTask.Result);
            Priorities = new ObservableCollection<string>(prioritiesTask.Result);
            HandlingMethods = new ObservableCollection<string>(handlingMethodsTask.Result);
            _dataService.CatalogChanged += DataService_CatalogChanged;
            Attachments = new ObservableCollection<AttachmentDraft>();
            Attachments.CollectionChanged += Attachments_CollectionChanged;
            NewCommand = new RelayCommand(ClearForm, () => CanCreateRecord);
            SaveCommand = new RelayCommand(Save, () => CanSave && !HasDuplicateRecordCode);
            BackCommand = new RelayCommand(_goBack);
            CancelCommand = new RelayCommand(CancelForm);
            DeleteCommand = new RelayCommand(DeleteCurrentRecord, () => CanDelete);
            RemoveAttachmentCommand = new RelayCommand(RemoveAttachment);
            OpenAttachmentCommand = new RelayCommand(OpenAttachment);
            _saveAttachmentChangesCommand = new RelayCommand(SaveAttachmentChanges, CanSaveAttachmentChanges);
            SaveAttachmentChangesCommand = _saveAttachmentChangesCommand;

            CloseSenderHistoryCommand = new RelayCommand(CloseSenderHistory);
            SaveResubmissionCommand = new RelayCommand(StageResubmission, () => CanSaveResubmission);
            OpenDetectedSenderHistoryCommand = new RelayCommand(OpenDetectedSenderHistory);
            ClearForm();
        }

        public ObservableCollection<string> ReceiveSources { get; }
        public ObservableCollection<string> ReceiverNames { get; }
        public ObservableCollection<AreaSelectionOption> Areas { get; }
        public ObservableCollection<AreaSelectionOption> FilteredAreas { get; }
        public ObservableCollection<string> CaseTypes { get; }
        public ObservableCollection<string> Fields { get; }
        public ObservableCollection<string> ContentGroups { get; }
        public ObservableCollection<string> Priorities { get; }
        public ObservableCollection<string> HandlingMethods { get; }
        public ObservableCollection<AttachmentDraft> Attachments { get; }
        public bool IsResubmission => !string.IsNullOrEmpty(_originalDraft?.OriginalRecordCode);
        public string ResubmissionSummary => IsResubmission
            ? $"{RecordStatusDisplay.GetDisplay(RecordStatuses.ResubmittedResolved)}. Tham chiếu hồ sơ {_originalDraft.OriginalRecordCode}. Không xác minh lại."
            : string.Empty;
        public bool HasAttachments => Attachments.Count > 0;
        public ICommand NewCommand { get; }
        public ICommand SaveCommand { get; }
        public ICommand BackCommand { get; }
        public ICommand CancelCommand { get; }
        public ICommand DeleteCommand { get; }
        public ICommand RemoveAttachmentCommand { get; }
        public ICommand OpenAttachmentCommand { get; }
        public ICommand SaveAttachmentChangesCommand { get; }
        public ICommand OpenDetectedSenderHistoryCommand { get; }
        public bool HasPotentialDuplicate
        {
            get => _hasPotentialDuplicate;
            private set => SetProperty(ref _hasPotentialDuplicate, value);
        }
        public string DuplicateSenderNotice => string.IsNullOrWhiteSpace(_selectedResubmissionOriginalCode)
            ? "Có hồ sơ trùng tên người gửi."
            : $"Đã chọn lưu là Hồ sơ trùng của {_selectedResubmissionOriginalCode}.";
        public bool CanWrite => CanSave;
        public bool CanCreateRecord => AuthContext.CanCreateRecord;
        public bool CanSave => IsEditingExistingRecord ? AuthContext.CanWrite : AuthContext.CanCreateRecord;
        public bool CanDelete => AuthContext.CanDeleteRecord && IsEditingExistingRecord;
        public bool IsEditingExistingRecord => !string.IsNullOrWhiteSpace(_editingRecordCode);
        public string SaveButtonText => IsEditingExistingRecord ? "Cập nhật" : "Lưu";

        public string RecordCode
        {
            get => _recordCode;
            set
            {
                if (SetProperty(ref _recordCode, value))
                {
                    RestartRecordCodeDuplicateCheck();
                }
            }
        }

        public bool HasDuplicateRecordCode
        {
            get => _hasDuplicateRecordCode;
            private set
            {
                if (SetProperty(ref _hasDuplicateRecordCode, value))
                {
                    (SaveCommand as RelayCommand)?.RaiseCanExecuteChanged();
                }
            }
        }

        public string RecordCodeWarning
        {
            get => _recordCodeWarning;
            private set => SetProperty(ref _recordCodeWarning, value);
        }

        private void RestartRecordCodeDuplicateCheck()
        {
            _recordCodeCheckTimer.Stop();
            _recordCodeCheckTimer.Start();
        }

        public void RefreshRecordCodeDuplicateCheck()
        {
            var code = RecordCodeRules.Normalize(RecordCode);
            if (string.IsNullOrWhiteSpace(code)
                || (IsEditingExistingRecord && string.Equals(code, _editingRecordCode, StringComparison.Ordinal)))
            {
                HasDuplicateRecordCode = false;
                RecordCodeWarning = string.Empty;
                return;
            }

            RecordFormDraft existing;
            try
            {
                existing = _dataService.GetRecordForm(code);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Records", "CheckRecordCodeDuplicate", ex, "Failed to check record code.", code);
                return;
            }

            var isDuplicate = !string.IsNullOrWhiteSpace(existing?.RecordCode)
                && !string.Equals(existing.RecordCode, _editingRecordCode, StringComparison.Ordinal);
            HasDuplicateRecordCode = isDuplicate;
            RecordCodeWarning = isDuplicate
                ? $"Số hồ sơ {code} đã tồn tại trong hệ thống. Vui lòng chọn số hồ sơ khác."
                : string.Empty;
        }

        private void SenderHistoryCheckTimer_Tick(object sender, EventArgs e)
        {
            _senderHistoryCheckTimer.Stop();
            RefreshPotentialDuplicateCheck();
        }

        private void RestartSenderHistoryCheck()
        {
            _senderHistoryCheckTimer?.Stop();
            if (!IsEditingExistingRecord && !string.IsNullOrEmpty(_selectedResubmissionOriginalCode)) return;
            HasPotentialDuplicate = false;
            if (!IsEditingExistingRecord
                && !string.IsNullOrWhiteSpace(SenderName))
            {
                _senderHistoryCheckTimer?.Start();
            }
        }

        public void RefreshPotentialDuplicateCheck()
        {
            _senderHistoryCheckTimer?.Stop();
            if (!IsEditingExistingRecord && !string.IsNullOrEmpty(_selectedResubmissionOriginalCode)) return;
            if (IsEditingExistingRecord
                || string.IsNullOrWhiteSpace(SenderName))
            {
                HasPotentialDuplicate = false;
                return;
            }

            try
            {
                var records = _dataService.GetSenderRecords(new RecordFormDraft { SenderName = SenderName });
                HasPotentialDuplicate = records.Count > 0;
            }
            catch (Exception ex)
            {
                HasPotentialDuplicate = false;
                AppLogger.Error("Records", "CheckDuplicateSender", ex, "Failed to check duplicate sender history.");
            }
        }
        public string ReceiveSource { get; set; }
        public string ReceiverName { get; set; }
        private string _senderName;
        public string SenderName
        {
            get => _senderName;
            set { if (SetProperty(ref _senderName, value)) RestartSenderHistoryCheck(); }
        }
        private string _senderPhone;
        public string SenderPhone
        {
            get => _senderPhone;
            set => SetProperty(ref _senderPhone, value);
        }
        public string ContactAddress { get; set; }
        public string IncidentAddress { get; set; }
        public string Content { get; set; }
        public string CaseType { get; set; }
        public string ContentGroup { get; set; }
        public string Field { get; set; }
        public string RelatedPerson { get; set; }
        public string ExpectedHandlingMethod { get; set; }
        public string SenderExpectedHandlingMethod { get; set; }
        public string SeverityLevel { get; set; }
        public string ExpectedResultDate { get; set; }
        public string Note { get; set; }
        public string AdditionalNote { get; set; }

        public void LoadRecord(string recordCode)
        {
            LoadRecord(_dataService.GetRecordForm(recordCode));
        }

        public void PrepareNewRecord()
        {
            ClearForm();
        }

        private void LoadRecord(RecordFormDraft record)
        {
            _editableAttachmentPaths.Clear();
            _selectedResubmissionOriginalCode = null;
            _selectedResubmissionReason = null;
            HasPotentialDuplicate = false;
            _editingRecordCode = record.RecordCode;
            RecordCode = record.RecordCode;
            ReceivedDate = record.ReceivedDate;
            SelectedReceivedDate = ParseDisplayDate(record.ReceivedDate);
            ReceiveSource = record.ReceiveSource;
            ReceiverName = record.ReceiverName;
            SenderName = record.SenderName;
            SenderPhone = record.SenderPhone;
            ContactAddress = record.ContactAddress;
            AreaName = record.AreaName;
            AreaSearchText = record.AreaName;
            IncidentAddress = record.IncidentAddress;
            Content = record.Content;
            CaseType = record.CaseType;
            ContentGroup = record.ContentGroup;
            Field = record.Field;
            RelatedPerson = record.RelatedPerson;
            ExpectedHandlingMethod = record.ExpectedHandlingMethod;
            SenderExpectedHandlingMethod = record.SenderExpectedHandlingMethod;
            SeverityLevel = record.SeverityLevel;
            ExpectedResultDate = record.ExpectedResultDate;
            SelectedExpectedResultDate = ParseDisplayDate(record.ExpectedResultDate);
            Note = record.Note;
            AdditionalNote = record.AdditionalNote;

            Attachments.Clear();
            foreach (var attachment in record.Attachments)
            {
                Attachments.Add(attachment);
            }

            _originalDraft = record;
            _originalDraft = BuildDraft();

            OnPropertyChanged(nameof(IsEditingExistingRecord));
            OnPropertyChanged(nameof(SaveButtonText));
            OnPropertyChanged(nameof(IsResubmission));
            OnPropertyChanged(nameof(ResubmissionSummary));
            RaisePermissionPropertyChanges();
            RaiseFormPropertyChanges();
        }

        private void ClearForm()
        {
            _editableAttachmentPaths.Clear();
            CloseSenderHistory();
            _selectedResubmissionOriginalCode = null;
            _selectedResubmissionReason = null;
            HasPotentialDuplicate = false;
            _editingRecordCode = null;
            _originalDraft = null;
            RecordCode = string.Empty;
            ReceivedDate = string.Empty;
            SelectedReceivedDate = null;
            ReceiveSource = null;
            ReceiverName = string.Empty;
            SenderName = string.Empty;
            SenderPhone = string.Empty;
            ContactAddress = string.Empty;
            AreaName = null;
            AreaSearchText = string.Empty;
            IncidentAddress = string.Empty;
            Content = string.Empty;
            CaseType = null;
            ContentGroup = null;
            Field = null;
            RelatedPerson = string.Empty;
            ExpectedHandlingMethod = null;
            SenderExpectedHandlingMethod = null;
            SeverityLevel = DefaultSeverityLevel;
            ExpectedResultDate = string.Empty;
            SelectedExpectedResultDate = null;
            Note = string.Empty;
            AdditionalNote = string.Empty;
            Attachments.Clear();
            OnPropertyChanged(nameof(IsEditingExistingRecord));
            OnPropertyChanged(nameof(DuplicateSenderNotice));
            OnPropertyChanged(nameof(SaveButtonText));
            OnPropertyChanged(nameof(IsResubmission));
            OnPropertyChanged(nameof(ResubmissionSummary));
            RaisePermissionPropertyChanges();
            RaiseFormPropertyChanges();
        }

        public void AddAttachmentFiles(string[] filePaths)
        {
            if (filePaths == null || filePaths.Length == 0)
            {
                return;
            }

            var skippedFiles = new System.Collections.Generic.List<string>();
            foreach (var filePath in filePaths)
            {
                if (string.IsNullOrWhiteSpace(filePath) || !System.IO.File.Exists(filePath))
                {
                    continue;
                }

                var fileInfo = new System.IO.FileInfo(filePath);
                if (!IsSupportedAttachment(fileInfo))
                {
                    skippedFiles.Add(fileInfo.Name);
                    continue;
                }

                if (Attachments.Any(item => string.Equals(item.FileName, fileInfo.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                Attachments.Add(new AttachmentDraft
                {
                    FileName = fileInfo.Name,
                    FileSize = FormatFileSize(fileInfo.Length),
                    FilePath = fileInfo.FullName,
                    Content = System.IO.File.ReadAllBytes(fileInfo.FullName)
                });
            }

            if (skippedFiles.Count > 0)
            {
                MessageBox.Show(
                    "Một số file không được thêm vì không đúng định dạng hoặc vượt quá 10MB/file:\n\n- " + string.Join("\n- ", skippedFiles),
                    "Tài liệu đính kèm",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void CancelForm()
        {
            if (!HasUnsavedDraft())
            {
                ClearForm();
                return;
            }

            var result = MessageBox.Show(
                "Bạn có chắc muốn hủy bỏ dữ liệu chưa lưu? Tất cả thông tin đang nhập sẽ bị xóa.",
                "Xác nhận hủy bỏ",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result == MessageBoxResult.Yes)
            {
                ClearForm();
            }
        }

        private void Save()
        {
            if (IsSenderHistoryOpen) return;
            if (!CanSave)
            {
                MessageBox.Show("Tài khoản hiện tại chỉ được xem dữ liệu.", "Phân quyền", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            RecordCode = RecordCodeRules.Normalize(RecordCode);
            var validationMessage = ValidateRequiredFields();
            if (!string.IsNullOrWhiteSpace(validationMessage))
            {
                MessageBox.Show(validationMessage, "Kiểm tra thông tin", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            RefreshRecordCodeDuplicateCheck();
            if (HasDuplicateRecordCode)
            {
                MessageBox.Show(RecordCodeWarning, "Số hồ sơ trùng", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                var draft = BuildDraft();
                var isEditing = IsEditingExistingRecord;
                PersistRecord(draft, isEditing);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Records", "SaveRecordForm", ex, "Failed to save record form.", RecordCode);
                MessageBox.Show($"Không thể lưu hồ sơ. Vui lòng kiểm tra lại dữ liệu.\n\nChi tiết: {ex.Message}", "Lỗi lưu hồ sơ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void PersistRecord(RecordFormDraft draft, bool isEditing, bool showConfirmation = true)
        {
            var savedRecordCode = _dataService.SaveRecordForm(draft, _editingRecordCode);
            RecordCode = savedRecordCode;
            _editingRecordCode = savedRecordCode;
            _originalDraft = draft;
            _originalDraft = BuildDraft();
            OnPropertyChanged(nameof(RecordCode));
            OnPropertyChanged(nameof(IsEditingExistingRecord));
            OnPropertyChanged(nameof(SaveButtonText));
            OnPropertyChanged(nameof(IsResubmission));
            OnPropertyChanged(nameof(ResubmissionSummary));
            RaisePermissionPropertyChanges();
            var actionText = isEditing ? "cập nhật" : "lưu";
            if (showConfirmation)
                MessageBox.Show($"Đã {actionText} hồ sơ vào cơ sở dữ liệu.", "Hồ sơ", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private bool OpenSenderHistory(RecordFormDraft draft)
        {
            var history = _dataService.GetSenderRecords(new RecordFormDraft { SenderName = draft.SenderName });
            if (history.Count == 0) return false;
            _pendingDraft = draft;
            SenderRecords.Clear();
            foreach (var item in history) SenderRecords.Add(item);
            ResubmissionReason = string.Empty;
            SenderHistoryError = string.Empty;
            IsSenderHistoryOpen = true;
            // History is newest first; a newer repeat must not hide an eligible original.
            SelectedSenderRecord = history.FirstOrDefault(item => item.CanLinkAsResubmission) ?? history.First();
            return true;
        }

        private void OpenDetectedSenderHistory()
        {
            if (!OpenSenderHistory(BuildDraft()) && string.IsNullOrEmpty(_selectedResubmissionOriginalCode))
            {
                HasPotentialDuplicate = false;
            }
        }

        private void CloseSenderHistory()
        {
            IsSenderHistoryOpen = false;
            _pendingDraft = null;
            SelectedSenderRecord = null;
            SenderRecords.Clear();
            SenderHistoryError = string.Empty;
            OnPropertyChanged(nameof(CanSaveResubmission));
            (SaveResubmissionCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }

        private void StageResubmission()
        {
            if (!IsSenderHistoryOpen || _pendingDraft == null) return;
            if (SelectedSenderRecord == null) { SenderHistoryError = "Vui lòng chọn hồ sơ gốc để liên kết gửi lại."; return; }
            if (!string.IsNullOrWhiteSpace(SelectedSenderRecord.OriginalRecordCode)) { SenderHistoryError = "Vui lòng chọn hồ sơ gốc, không chọn một hồ sơ gửi lại."; return; }
            if (string.IsNullOrWhiteSpace(ResubmissionReason))
            {
                SenderHistoryError = "Vui lòng ghi lý do xác nhận hồ sơ gửi lại.";
                return;
            }
            var code = SelectedSenderRecord.RecordCode;
            RecordFormDraft original;
            try
            {
                original = _dataService.GetRecordForm(code);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Records", "LoadResubmissionOriginal", ex, "Failed to load original record.", code);
                SenderHistoryError = "Không tải được hồ sơ gốc. Vui lòng thử lại.";
                return;
            }
            if (original == null || original.RecordCode != code || !string.IsNullOrEmpty(original.OriginalRecordCode))
            {
                SenderHistoryError = "Hồ sơ gốc không còn khả dụng. Vui lòng chọn lại.";
                return;
            }

            FillFromOriginal(original);
            // Autofill may have scheduled another name lookup.
            _senderHistoryCheckTimer?.Stop();
            HasPotentialDuplicate = true;
            _selectedResubmissionOriginalCode = code;
            _selectedResubmissionReason = ResubmissionReason.Trim();
            OnPropertyChanged(nameof(DuplicateSenderNotice));
            CloseSenderHistory();
        }

        private void FillFromOriginal(RecordFormDraft original)
        {
            if (!string.IsNullOrWhiteSpace(original.SenderName)) SenderName = original.SenderName;
            if (!string.IsNullOrWhiteSpace(original.SenderPhone)) SenderPhone = original.SenderPhone;
            if (!string.IsNullOrWhiteSpace(original.ContactAddress)) ContactAddress = original.ContactAddress;
            if (!string.IsNullOrWhiteSpace(original.AreaName)) AreaName = original.AreaName;
            if (!string.IsNullOrWhiteSpace(original.IncidentAddress)) IncidentAddress = original.IncidentAddress;
            if (!string.IsNullOrWhiteSpace(original.Content)) Content = original.Content;
            if (!string.IsNullOrWhiteSpace(original.CaseType)) CaseType = original.CaseType;
            if (!string.IsNullOrWhiteSpace(original.ContentGroup)) ContentGroup = original.ContentGroup;
            if (!string.IsNullOrWhiteSpace(original.Field)) Field = original.Field;
            if (!string.IsNullOrWhiteSpace(original.RelatedPerson)) RelatedPerson = original.RelatedPerson;
            if (!string.IsNullOrWhiteSpace(original.ExpectedHandlingMethod)) ExpectedHandlingMethod = original.ExpectedHandlingMethod;
            if (!string.IsNullOrWhiteSpace(original.SenderExpectedHandlingMethod)) SenderExpectedHandlingMethod = original.SenderExpectedHandlingMethod;
            if (!string.IsNullOrWhiteSpace(original.SeverityLevel)) SeverityLevel = original.SeverityLevel;
            if (!string.IsNullOrWhiteSpace(original.Note)) Note = original.Note;
            if (!string.IsNullOrWhiteSpace(original.AdditionalNote)) AdditionalNote = original.AdditionalNote;
            if (!string.IsNullOrWhiteSpace(original.ExpectedResultDate))
            {
                SelectedExpectedResultDate = ParseDisplayDate(original.ExpectedResultDate);
                ExpectedResultDate = original.ExpectedResultDate;
            }
            RaiseFormPropertyChanges();
        }

        private void DeleteCurrentRecord()
        {
            if (!CanDelete)
            {
                MessageBox.Show("Tài khoản hiện tại chỉ được xem dữ liệu.", "Phân quyền", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var recordCode = string.IsNullOrWhiteSpace(_editingRecordCode) ? RecordCode : _editingRecordCode;
            if (string.IsNullOrWhiteSpace(recordCode))
            {
                MessageBox.Show("Chưa có hồ sơ để xóa.", "Xóa hồ sơ", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var result = MessageBox.Show(
                $"Chuyển hồ sơ {recordCode} vào thùng rác? Bạn có thể khôi phục tại trang Danh sách hồ sơ.",
                "Xác nhận xóa hồ sơ",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result != MessageBoxResult.Yes)
            {
                return;
            }

            try
            {
                if (_dataService.DeleteRecord(recordCode))
                {
                    AppLogger.Info("Records", "DeleteRecord", "Record deleted.", recordCode);
                    MessageBox.Show("Đã chuyển hồ sơ vào thùng rác. Bạn có thể khôi phục tại Danh sách hồ sơ → Thùng rác.", "Xóa hồ sơ", MessageBoxButton.OK, MessageBoxImage.Information);
                    ClearForm();
                    return;
                }

                MessageBox.Show("Không tìm thấy hồ sơ trong cơ sở dữ liệu.", "Xóa hồ sơ", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Records", "DeleteRecord", ex, "Failed to delete record.", recordCode);
                MessageBox.Show($"Không thể xóa hồ sơ.\n\nChi tiết: {ex.Message}", "Lỗi xóa hồ sơ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private RecordFormDraft BuildDraft()
        {
            return new RecordFormDraft
            {
                SenderId = _originalDraft?.SenderId,
                OriginalRecordCode = _originalDraft?.OriginalRecordCode ?? _selectedResubmissionOriginalCode,
                ResubmissionReason = _originalDraft?.ResubmissionReason ?? _selectedResubmissionReason,
                RecordCode = RecordCode,
                ReceivedDate = ReceivedDate,
                ReceiveSource = ReceiveSource,
                ReceiverName = ReceiverName,
                SenderName = SenderName,
                SenderPhone = SenderPhone,
                ContactAddress = ContactAddress,
                AreaName = AreaName,
                IncidentAddress = IncidentAddress,
                Content = Content,
                CaseType = CaseType,
                ContentGroup = ContentGroup,
                Field = Field,
                RelatedPerson = RelatedPerson,
                ExpectedHandlingMethod = ExpectedHandlingMethod,
                SenderExpectedHandlingMethod = SenderExpectedHandlingMethod,
                SeverityLevel = SeverityLevel,
                ExpectedResultDate = ExpectedResultDate,
                Note = Note,
                AdditionalNote = AdditionalNote,
                Attachments = Attachments.ToList()
            };
        }

        private bool HasUnsavedDraft()
        {
            return SelectedReceivedDate.HasValue
                || SelectedExpectedResultDate.HasValue
                || !string.IsNullOrWhiteSpace(ReceiveSource)
                || !string.IsNullOrWhiteSpace(ReceiverName)
                || !string.IsNullOrWhiteSpace(SenderName)
                || !string.IsNullOrWhiteSpace(SenderPhone)
                || !string.IsNullOrWhiteSpace(ContactAddress)
                || !string.IsNullOrWhiteSpace(AreaName)
                || !string.IsNullOrWhiteSpace(IncidentAddress)
                || !string.IsNullOrWhiteSpace(Content)
                || !string.IsNullOrWhiteSpace(CaseType)
                || !string.IsNullOrWhiteSpace(ContentGroup)
                || !string.IsNullOrWhiteSpace(Field)
                || !string.IsNullOrWhiteSpace(RelatedPerson)
                || !string.IsNullOrWhiteSpace(ExpectedHandlingMethod)
                || !string.IsNullOrWhiteSpace(SenderExpectedHandlingMethod)
                || (!string.IsNullOrWhiteSpace(SeverityLevel)
                    && !string.Equals(SeverityLevel, DefaultSeverityLevel, StringComparison.Ordinal))
                || !string.IsNullOrWhiteSpace(ExpectedResultDate)
                || !string.IsNullOrWhiteSpace(Note)
                || !string.IsNullOrWhiteSpace(AdditionalNote)
                || Attachments.Count > 0;
        }

        public bool ConfirmLeaveWithoutSaving()
        {
            var hasUnsavedChanges = IsEditingExistingRecord
                ? !AreDraftsEqual(_originalDraft, BuildDraft())
                : HasUnsavedDraft();

            if (!hasUnsavedChanges)
            {
                return true;
            }

            var result = MessageBox.Show(
                IsEditingExistingRecord
                    ? "Hồ sơ đang chỉnh sửa chưa được cập nhật. Nếu rời trang, dữ liệu thay đổi sẽ bị mất."
                    : "Dữ liệu hồ sơ chưa được lưu. Nếu rời trang, dữ liệu đã nhập sẽ bị mất.",
                "Xác nhận rời trang",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            return result == MessageBoxResult.Yes;
        }

        private static bool AreDraftsEqual(RecordFormDraft left, RecordFormDraft right)
        {
            if (left == null || right == null)
            {
                return left == right;
            }

            return string.Equals(left.RecordCode, right.RecordCode, StringComparison.Ordinal)
                && string.Equals(left.ReceivedDate, right.ReceivedDate, StringComparison.Ordinal)
                && string.Equals(left.ReceiveSource, right.ReceiveSource, StringComparison.Ordinal)
                && string.Equals(left.ReceiverName, right.ReceiverName, StringComparison.Ordinal)
                && string.Equals(left.SenderName, right.SenderName, StringComparison.Ordinal)
                && string.Equals(left.SenderPhone, right.SenderPhone, StringComparison.Ordinal)
                && string.Equals(left.ContactAddress, right.ContactAddress, StringComparison.Ordinal)
                && string.Equals(left.AreaName, right.AreaName, StringComparison.Ordinal)
                && string.Equals(left.IncidentAddress, right.IncidentAddress, StringComparison.Ordinal)
                && string.Equals(left.Content, right.Content, StringComparison.Ordinal)
                && string.Equals(left.CaseType, right.CaseType, StringComparison.Ordinal)
                && string.Equals(left.ContentGroup, right.ContentGroup, StringComparison.Ordinal)
                && string.Equals(left.Field, right.Field, StringComparison.Ordinal)
                && string.Equals(left.RelatedPerson, right.RelatedPerson, StringComparison.Ordinal)
                && string.Equals(left.ExpectedHandlingMethod, right.ExpectedHandlingMethod, StringComparison.Ordinal)
                && string.Equals(left.SenderExpectedHandlingMethod, right.SenderExpectedHandlingMethod, StringComparison.Ordinal)
                && string.Equals(left.SeverityLevel, right.SeverityLevel, StringComparison.Ordinal)
                && string.Equals(left.ExpectedResultDate, right.ExpectedResultDate, StringComparison.Ordinal)
                && string.Equals(left.Note, right.Note, StringComparison.Ordinal)
                && string.Equals(left.AdditionalNote, right.AdditionalNote, StringComparison.Ordinal)
                && AreAttachmentsEqual(left.Attachments, right.Attachments);
        }

        private static bool AreAttachmentsEqual(
            System.Collections.Generic.IReadOnlyList<AttachmentDraft> left,
            System.Collections.Generic.IReadOnlyList<AttachmentDraft> right)
        {
            if (left == null || right == null || left.Count != right.Count)
            {
                return left == right;
            }

            for (var index = 0; index < left.Count; index++)
            {
                if (!string.Equals(left[index].FileName, right[index].FileName, StringComparison.Ordinal)
                    || !string.Equals(left[index].FileSize, right[index].FileSize, StringComparison.Ordinal)
                    || !string.Equals(left[index].FilePath, right[index].FilePath, StringComparison.Ordinal)
                    || !AreAttachmentContentsEqual(left[index].Content, right[index].Content))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool AreAttachmentContentsEqual(byte[] left, byte[] right)
        {
            return ReferenceEquals(left, right)
                || (left != null && right != null && left.SequenceEqual(right));
        }

        private void RemoveAttachment(object parameter)
        {
            if (parameter is AttachmentDraft attachment)
            {
                _editableAttachmentPaths.Remove(GetAttachmentEditKey(attachment.FileName));
                Attachments.Remove(attachment);
                _saveAttachmentChangesCommand.RaiseCanExecuteChanged();
            }
        }

        private void OpenAttachment(object parameter)
        {
            if (parameter is not AttachmentDraft attachment || string.IsNullOrWhiteSpace(attachment.FileName))
            {
                MessageBox.Show("Tài liệu này chưa có đường dẫn file để mở.", "Xem tài liệu", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                string localPath;
                if (attachment.Content != null && System.IO.File.Exists(attachment.FilePath))
                {
                    localPath = attachment.FilePath;
                }
                else if (CanSave && attachment.CanSaveEditedContent)
                {
                    var editKey = GetAttachmentEditKey(attachment.FileName);
                    if (!_editableAttachmentPaths.TryGetValue(editKey, out localPath) || !System.IO.File.Exists(localPath))
                    {
                        var editFolder = System.IO.Path.Combine(
                            System.IO.Path.GetTempPath(),
                            "QuanLyHoSo",
                            "AttachmentEdits",
                            Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture),
                            SanitizePathSegment(RecordCode, "record"));
                        System.IO.Directory.CreateDirectory(editFolder);
                        localPath = System.IO.Path.Combine(editFolder, System.IO.Path.GetFileName(attachment.FileName));
                        _dataService.DownloadAttachment(RecordCode, attachment.FileName, localPath);
                    }
                }
                else
                {
                    localPath = _dataService.GetAttachmentFilePath(RecordCode, attachment.FileName);
                }

                if (attachment.CanSaveEditedContent)
                {
                    _editableAttachmentPaths[GetAttachmentEditKey(attachment.FileName)] = localPath;
                    _saveAttachmentChangesCommand.RaiseCanExecuteChanged();
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = localPath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Không thể mở tài liệu.\n{ex.Message}", "Xem tài liệu", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private bool CanSaveAttachmentChanges(object parameter)
        {
            if (!CanSave || parameter is not AttachmentDraft attachment || !attachment.CanSaveEditedContent)
            {
                return false;
            }

            return _editableAttachmentPaths.TryGetValue(GetAttachmentEditKey(attachment.FileName), out var localPath)
                && System.IO.File.Exists(localPath);
        }

        private void SaveAttachmentChanges(object parameter)
        {
            if (parameter is not AttachmentDraft attachment || !CanSaveAttachmentChanges(attachment))
            {
                MessageBox.Show("Hãy mở tài liệu Word trước, chỉnh sửa và bấm Save trong Word rồi chọn Lưu bản chỉnh sửa.", "Lưu tài liệu", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var localPath = _editableAttachmentPaths[GetAttachmentEditKey(attachment.FileName)];
            try
            {
                var fileInfo = new System.IO.FileInfo(localPath);
                if (fileInfo.Length > 10 * 1024 * 1024)
                {
                    MessageBox.Show("Tài liệu vượt quá dung lượng tối đa 10 MB.", "Lưu tài liệu", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var updatedAttachment = new AttachmentDraft
                {
                    FileName = attachment.FileName,
                    FileSize = FormatFileSize(fileInfo.Length),
                    FilePath = localPath,
                    Content = System.IO.File.ReadAllBytes(localPath)
                };
                var index = Attachments.IndexOf(attachment);
                if (index >= 0)
                {
                    Attachments[index] = updatedAttachment;
                    _editableAttachmentPaths[GetAttachmentEditKey(updatedAttachment.FileName)] = localPath;
                }

                MessageBox.Show("Đã cập nhật bản chỉnh sửa trong danh sách đính kèm. Bấm Lưu/Cập nhật để lưu hồ sơ.", "Lưu tài liệu", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (System.IO.IOException ex)
            {
                MessageBox.Show($"Không thể đọc tài liệu. Hãy bấm Save và đóng tài liệu trong Word rồi thử lại.\n\nChi tiết: {ex.Message}", "Lưu tài liệu", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Attachments", "StageUpdatedContent", ex, "Failed to stage updated attachment content.", RecordCode);
                MessageBox.Show($"Không thể lưu bản chỉnh sửa.\n\nChi tiết: {ex.Message}", "Lưu tài liệu", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _saveAttachmentChangesCommand.RaiseCanExecuteChanged();
            }
        }

        private string GetAttachmentEditKey(string fileName)
        {
            return System.IO.Path.GetFileName(fileName ?? string.Empty);
        }

        private static string SanitizePathSegment(string value, string fallback)
        {
            var invalidCharacters = System.IO.Path.GetInvalidFileNameChars();
            var sanitized = new string((value ?? string.Empty)
                .Trim()
                .Select(character => invalidCharacters.Contains(character) ? '_' : character)
                .ToArray());
            return string.IsNullOrWhiteSpace(sanitized) ? fallback : sanitized;
        }

        private string ValidateRequiredFields()
        {
            var missingFields = new[]
            {
                (Name: "Số hồ sơ / Số đơn", IsMissing: string.IsNullOrWhiteSpace(RecordCode)),
                (Name: "Ngày tiếp nhận", IsMissing: !SelectedReceivedDate.HasValue),
                (Name: "Nguồn tiếp nhận", IsMissing: string.IsNullOrWhiteSpace(ReceiveSource)),
                (Name: "Người tiếp nhận", IsMissing: string.IsNullOrWhiteSpace(ReceiverName)),
                (Name: "Người gửi đơn / Người tố giác", IsMissing: string.IsNullOrWhiteSpace(SenderName)),
                (Name: "Địa chỉ liên hệ", IsMissing: string.IsNullOrWhiteSpace(ContactAddress)),
                (Name: "Địa bàn (xã/phường/đặc khu)", IsMissing: string.IsNullOrWhiteSpace(AreaName)),
                (Name: "Nội dung đơn / Nội dung vụ việc", IsMissing: string.IsNullOrWhiteSpace(Content)),
                (Name: "Loại vụ việc", IsMissing: string.IsNullOrWhiteSpace(CaseType)),
                (Name: "Nhóm nội dung", IsMissing: string.IsNullOrWhiteSpace(ContentGroup)),
                (Name: "Lĩnh vực", IsMissing: string.IsNullOrWhiteSpace(Field))
            }
            .Where(field => field.IsMissing)
            .Select(field => field.Name)
            .ToList();

            if (missingFields.Count == 0) return string.Empty;

            return "Vui lòng nhập đầy đủ các thông tin bắt buộc:\n\n- " + string.Join("\n- ", missingFields);
        }

        private void RaisePermissionPropertyChanges()
        {
            OnPropertyChanged(nameof(CanWrite));
            OnPropertyChanged(nameof(CanCreateRecord));
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(CanDelete));
            (NewCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (SaveCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (DeleteCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }

        private void RaiseFormPropertyChanges()
        {
            OnPropertyChanged(nameof(RecordCode));
            OnPropertyChanged(nameof(ReceivedDate));
            OnPropertyChanged(nameof(SelectedReceivedDate));
            OnPropertyChanged(nameof(ReceiveSource));
            OnPropertyChanged(nameof(ReceiverName));
            OnPropertyChanged(nameof(SenderName));
            OnPropertyChanged(nameof(SenderPhone));
            OnPropertyChanged(nameof(ContactAddress));
            OnPropertyChanged(nameof(AreaName));
            OnPropertyChanged(nameof(AreaSearchText));
            OnPropertyChanged(nameof(AreaDisplayName));
            OnPropertyChanged(nameof(IncidentAddress));
            OnPropertyChanged(nameof(Content));
            OnPropertyChanged(nameof(CaseType));
            OnPropertyChanged(nameof(ContentGroup));
            OnPropertyChanged(nameof(Field));
            OnPropertyChanged(nameof(RelatedPerson));
            OnPropertyChanged(nameof(ExpectedHandlingMethod));
            OnPropertyChanged(nameof(SenderExpectedHandlingMethod));
            OnPropertyChanged(nameof(SeverityLevel));
            OnPropertyChanged(nameof(ExpectedResultDate));
            OnPropertyChanged(nameof(SelectedExpectedResultDate));
            OnPropertyChanged(nameof(Note));
            OnPropertyChanged(nameof(AdditionalNote));
            OnPropertyChanged(nameof(HasAttachments));
        }

        private string _receivedDate;
        public string ReceivedDate
        {
            get => _receivedDate;
            set => SetProperty(ref _receivedDate, value);
        }

        private DateTime? _selectedReceivedDate;
        public DateTime? SelectedReceivedDate
        {
            get => _selectedReceivedDate;
            set
            {
                if (SetProperty(ref _selectedReceivedDate, value))
                {
                    ReceivedDate = value.HasValue
                        ? value.Value.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("vi-VN"))
                        : string.Empty;
                }
            }
        }

        private DateTime? _selectedExpectedResultDate;
        public DateTime? SelectedExpectedResultDate
        {
            get => _selectedExpectedResultDate;
            set
            {
                if (SetProperty(ref _selectedExpectedResultDate, value))
                {
                    ExpectedResultDate = value.HasValue
                        ? value.Value.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("vi-VN"))
                        : string.Empty;
                }
            }
        }

        private string _areaName;
        public string AreaName
        {
            get => _areaName;
            set
            {
                if (!SetProperty(ref _areaName, value))
                {
                    return;
                }

                if (!string.Equals(_areaSearchText, value, System.StringComparison.Ordinal))
                {
                    AreaSearchText = value;
                }

                OnPropertyChanged(nameof(AreaDisplayName));
            }
        }

        public string AreaDisplayName => string.IsNullOrWhiteSpace(AreaName)
            ? "Chọn địa bàn"
            : AreaSelectionOptions.GetDisplayName(Areas, AreaName);

        private string _areaSearchText;
        public string AreaSearchText
        {
            get => _areaSearchText;
            set
            {
                if (!SetProperty(ref _areaSearchText, value))
                {
                    return;
                }

                ReplaceAreaOptions(FilteredAreas, AreaSelectionOptions.Filter(Areas, value));

                var exactMatch = AreaSelectionOptions.Flatten(Areas).FirstOrDefault(area => area.IsSelectable && string.Equals(area.DisplayName, value, System.StringComparison.CurrentCultureIgnoreCase));
                if (exactMatch != null && !string.Equals(_areaName, exactMatch.FilterValue, System.StringComparison.Ordinal))
                {
                    _areaName = exactMatch.FilterValue;
                    OnPropertyChanged(nameof(AreaName));
                    OnPropertyChanged(nameof(AreaDisplayName));
                }
            }
        }

        private static void ReplaceAreaOptions(ObservableCollection<AreaSelectionOption> target, ObservableCollection<AreaSelectionOption> source)
        {
            target.Clear();
            foreach (var item in source)
            {
                target.Add(item);
            }
        }

        private void DataService_CatalogChanged(string catalogType)
        {
            switch (catalogType)
            {
                case "ReceiveSource":
                    RefreshCatalogValues(ReceiveSources, catalogType, ReceiveSource, value => ReceiveSource = value, nameof(ReceiveSource));
                    break;
                case "ProcessorName":
                    RefreshListValues(ReceiverNames, _dataService.GetProcessorNames(), ReceiverName, value => ReceiverName = value, nameof(ReceiverName));
                    break;
                case "CaseType":
                    RefreshCatalogValues(CaseTypes, catalogType, CaseType, value => CaseType = value, nameof(CaseType));
                    break;
                case "Field":
                    RefreshCatalogValues(Fields, catalogType, Field, value => Field = value, nameof(Field));
                    break;
                case "ContentGroup":
                    RefreshCatalogValues(ContentGroups, catalogType, ContentGroup, value => ContentGroup = value, nameof(ContentGroup));
                    break;
                case "Priority":
                    RefreshCatalogValues(Priorities, catalogType, SeverityLevel, value => SeverityLevel = value, nameof(SeverityLevel));
                    if (!string.IsNullOrWhiteSpace(SeverityLevel) && !Priorities.Contains(SeverityLevel))
                    {
                        SeverityLevel = Priorities.Contains(DefaultSeverityLevel) ? DefaultSeverityLevel : null;
                        OnPropertyChanged(nameof(SeverityLevel));
                    }
                    break;
                case "ExpectedHandlingMethod":
                    RefreshCatalogValues(HandlingMethods, catalogType, ExpectedHandlingMethod, value => ExpectedHandlingMethod = value, nameof(ExpectedHandlingMethod));
                    if (!string.IsNullOrWhiteSpace(SenderExpectedHandlingMethod) && !HandlingMethods.Contains(SenderExpectedHandlingMethod))
                    {
                        SenderExpectedHandlingMethod = null;
                        OnPropertyChanged(nameof(SenderExpectedHandlingMethod));
                    }
                    break;
            }
        }

        private void RefreshCatalogValues(ObservableCollection<string> target, string catalogType, string selectedValue, Action<string> setSelectedValue, string selectedPropertyName)
        {
            target.Clear();
            foreach (var item in _dataService.GetCatalogValues(catalogType))
            {
                target.Add(item);
            }

            if (!string.IsNullOrWhiteSpace(selectedValue) && !target.Contains(selectedValue))
            {
                setSelectedValue(null);
                OnPropertyChanged(selectedPropertyName);
            }
        }

        private void RefreshListValues(ObservableCollection<string> target, System.Collections.Generic.IEnumerable<string> values, string selectedValue, Action<string> setSelectedValue, string selectedPropertyName)
        {
            target.Clear();
            foreach (var item in values)
            {
                target.Add(item);
            }

            if (!string.IsNullOrWhiteSpace(selectedValue) && !target.Contains(selectedValue))
            {
                setSelectedValue(null);
                OnPropertyChanged(selectedPropertyName);
            }
        }

        private bool FilterArea(object item)
        {
            if (!(item is AreaSelectionOption area))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(AreaSearchText))
            {
                return true;
            }

            return NormalizeText(area.DisplayName).Contains(NormalizeText(AreaSearchText))
                || NormalizeText(area.GroupName).Contains(NormalizeText(AreaSearchText))
                || area.Children.Any(child => NormalizeText(child.DisplayName).Contains(NormalizeText(AreaSearchText)));
        }

        private static string NormalizeText(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var normalized = value.ToLower(CultureInfo.CurrentCulture).Normalize(NormalizationForm.FormD);
            var builder = new StringBuilder(normalized.Length);

            foreach (var character in normalized)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                {
                    builder.Append(character);
                }
            }

            return builder.ToString()
                .Replace('đ', 'd')
                .Replace('Đ', 'd')
                .Normalize(NormalizationForm.FormC);
        }

        private static DateTime? ParseDisplayDate(string value)
        {
            if (DateTime.TryParseExact(value, "dd/MM/yyyy", CultureInfo.GetCultureInfo("vi-VN"), DateTimeStyles.None, out var exactDate))
            {
                return exactDate;
            }

            return DateTime.TryParse(value, CultureInfo.GetCultureInfo("vi-VN"), DateTimeStyles.None, out var date)
                ? date
                : (DateTime?)null;
        }

        private static bool IsSupportedAttachment(System.IO.FileInfo fileInfo)
        {
            const long maxFileSize = 10 * 1024 * 1024;
            var extension = fileInfo.Extension?.ToLowerInvariant();
            return fileInfo.Length <= maxFileSize
                && (extension == ".pdf" || extension == ".doc" || extension == ".docx" || extension == ".jpg" || extension == ".jpeg" || extension == ".png");
        }

        private static string FormatFileSize(long bytes)
        {
            if (bytes >= 1024 * 1024)
            {
                return $"{bytes / 1024d / 1024d:0.#} MB";
            }

            return $"{Math.Max(1, bytes / 1024)} KB";
        }

        private void Attachments_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            OnPropertyChanged(nameof(HasAttachments));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _recordCodeCheckTimer?.Stop();
                _senderHistoryCheckTimer?.Stop();
                _senderHistoryCheckTimer.Tick -= SenderHistoryCheckTimer_Tick;
                _dataService.CatalogChanged -= DataService_CatalogChanged;
                Attachments.CollectionChanged -= Attachments_CollectionChanged;
            }

            base.Dispose(disposing);
        }
    }
}
