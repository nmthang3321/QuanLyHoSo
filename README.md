# Phần mềm Quản lý hồ sơ

Hướng dẫn dành cho người tiếp nhận, cán bộ xử lý và lãnh đạo theo dõi hồ sơ tại An Giang. Phần mềm đang trong giai đoạn thử nghiệm và hoàn thiện yêu cầu.

Mở **QuanLyHoSo Client** trên máy trạm, kết nối tới **QuanLyHoSo Server** trong mạng nội bộ rồi đăng nhập. Từ màn hình **Tổng quan**, chọn công việc trên thanh bên trái.

- [Nhập hồ sơ](#1-nhập-hồ-sơ) dành cho quản trị viên tiếp nhận đơn, kiểm tra trùng, đính kèm tài liệu và chỉnh sửa hồ sơ.
- [Xử lý hồ sơ](#2-xử-lý-hồ-sơ) hướng dẫn phân công, xác minh, tạo 5 mẫu Word, chuyển đơn và ghi nhận kết quả.

Quản trị viên có thể phân công và cập nhật hồ sơ. Cán bộ chỉ cập nhật hồ sơ được giao cho mình. Lãnh đạo có thể mở chi tiết xử lý để theo dõi ở chế độ chỉ đọc.

<details>
<summary>Cấu hình kết nối cho quản trị viên khi mạng nội bộ chặn HTTP</summary>

1. Kiểm tra với quản trị mạng rằng các máy được phép dùng SMB Named Pipes tới máy chủ qua TCP 445. Không chia sẻ thư mục chứa file `.db`, bản sao lưu hoặc tài liệu.
2. Khi cài Server, chọn **SMB named pipes only** để chạy riêng SMB. Chỉ chọn **HTTP and SMB named pipes** nếu cần phục vụ cả máy trạm HTTP cũ và mạng cho phép. Giữ nguyên đường dẫn dữ liệu của đơn vị khi nâng cấp.
3. Trên Server, sao chép địa chỉ SMB. Khi cài Client, nhập địa chỉ đó, ví dụ `smb://SERVER-PC/QuanLyHoSo`. Thay `SERVER-PC` bằng tên máy chủ thật.
4. Với Client đã cài bản hỗ trợ SMB, đóng ứng dụng rồi sửa trường `AdminServerUrl` trong `%LocalAppData%\QuanLyHoSo\Settings\path-settings.json`. Giữ `DataAccessMode` là `Client`. Mở lại ứng dụng bằng tài khoản Windows được phép kết nối rồi đăng nhập bằng tài khoản phần mềm.
5. Trước khi triển khai rộng, thử trên hai máy với dữ liệu kiểm thử. Kiểm tra quyền xem hồ sơ, tải tài liệu và kết nối lại sau khi khởi động lại Server. Nếu không kết nối được, kiểm tra chế độ Server, tên máy và quyền Windows với quản trị mạng.

Ở chế độ SMB, gói khôi phục gửi từ Client phải nhỏ hơn 192 MiB do giới hạn kích thước yêu cầu. Xem [hướng dẫn cấu hình kỹ thuật](engineering/infra/LAN_API.md#windows-named-pipes) để giới hạn nhóm tài khoản Windows và thiết lập xác thực hai chiều.

</details>

## 1. Nhập hồ sơ

### 1.1. Tạo hồ sơ mới

Chọn **Nhập dữ liệu**. Chuẩn bị đơn gốc, thông tin tiếp nhận và các tài liệu kèm theo. Điền các trường có dấu **\*** theo thứ tự dưới đây.

| Nhóm thông tin | Cách nhập |
|---|---|
| Số hồ sơ / Số đơn | Nhập đúng số, ký hiệu trên sổ tiếp nhận. Có thể dùng chữ, số và dấu phân cách, ví dụ `125/ĐN-2026`. Phần mềm giữ nguyên chữ hoa, chữ thường và bỏ khoảng trắng ở hai đầu. |
| Tiếp nhận | Chọn **Ngày tiếp nhận**, **Nguồn tiếp nhận** và **Người tiếp nhận**. Ngày tiếp nhận là ngày đơn vị nhận đơn, có thể khác ngày người gửi viết đơn. |
| Người gửi | Nhập **Người gửi đơn / Người tố giác** và **Địa chỉ liên hệ**. Bổ sung **Số điện thoại** nếu có để đối chiếu lịch sử. |
| Địa bàn | Mở danh sách, gõ từ khóa hoặc mở nhóm địa bàn, rồi chọn một xã, phường hoặc đặc khu cụ thể. Có thể để trống **Địa chỉ xảy ra vụ việc**. |
| Nội dung | Nhập **Nội dung đơn / Nội dung vụ việc**. Nêu rõ sự việc, thời điểm, địa điểm và yêu cầu của người gửi. Phần mềm dùng nội dung này khi tạo văn bản. |
| Phân loại | Chọn **Loại vụ việc**, **Nhóm nội dung** và **Lĩnh vực**. Kiểm tra **Mức độ vụ việc** vì giá trị mặc định là **Ít nghiêm trọng**. |

**Số hồ sơ phải duy nhất.** Phần mềm không tự cấp số. Nếu xuất hiện cảnh báo màu đỏ và nút **Lưu** bị khóa, hãy tra lại số trong **Danh sách hồ sơ**. Nếu chỉ cần sửa thông tin đã nhập, mở hồ sơ cũ bằng biểu tượng bút chì. Hồ sơ trong **Thùng rác** vẫn giữ số đã cấp.

### 1.2. Kiểm tra lịch sử và nhận diện đơn gửi lại

Sau khi nhập tên người gửi, chờ khoảng 0,4 giây để phần mềm tra lịch sử. Nếu đã nhập địa bàn hoặc số điện thoại, phần mềm chỉ hiển thị các hồ sơ khớp thêm thông tin đó. Trường để trống được bỏ qua khi tra cứu. Bạn vẫn phải chọn địa bàn trước khi lưu.

Khi thấy cảnh báo, bấm liên kết trong cảnh báo để so sánh hồ sơ. Đối chiếu tên, địa chỉ, nội dung và lịch sử xử lý trước khi quyết định. Hai người có thể trùng tên, và một người có thể gửi nhiều vụ việc khác nhau.

- **Vụ việc độc lập.** Đóng bảng so sánh, hoàn tất biểu mẫu và bấm **Lưu**. Cảnh báo trùng tên không ngăn tạo hồ sơ mới.
- **Gửi lại cùng vụ việc.** Chọn dòng hồ sơ gốc, nhập **Lý do gửi lại** và bấm **Xác nhận hồ sơ gửi lại**. Kiểm tra số hồ sơ gốc trên biểu mẫu, sau đó bấm **Lưu** để hoàn tất liên kết.

Có thể chọn hồ sơ gốc đang xử lý. Nếu nút xác nhận bị khóa, kiểm tra xem bạn có đang chọn một dòng gửi lại hay không. Sau khi xác nhận, nếu sửa tên người gửi, địa bàn hoặc số điện thoại, hãy đối chiếu và chọn lại hồ sơ gốc.

Đơn gửi lại có số, ngày tiếp nhận, nội dung và tài liệu riêng. Cán bộ tiếp tục xử lý trên hồ sơ gốc. Đơn gửi lại không được tính thêm vào số hồ sơ đã giải quyết.

### 1.3. Đính kèm tài liệu và lưu

1. Bấm **Chọn file** hoặc kéo thả tài liệu vào vùng đính kèm. Hệ thống nhận PDF, Word (`.doc`, `.docx`), JPG/JPEG và PNG, tối đa **10 MB mỗi file**.
2. Rê chuột lên biểu tượng cạnh tên file để xem chức năng. Mở file để kiểm tra, tải về nếu cần một bản trên máy hoặc gỡ file đã chọn nhầm.
3. Nếu sửa tài liệu Word, hãy mở file từ phần mềm, lưu trong Word bằng **Ctrl+S**, rồi đóng Word. Quay lại danh sách đính kèm và bấm **Lưu bản Word đã chỉnh sửa vào hồ sơ**.
4. Bấm **Lưu** ở cuối biểu mẫu, chờ thông báo thành công rồi tra lại số vừa nhập trong **Danh sách hồ sơ**. Khi chỉnh sửa hồ sơ có sẵn, bấm **Cập nhật**.

Ở màn hình nhập liệu, thao tác lưu bản Word chỉ cập nhật file trong danh sách chờ. Bạn cần lưu cả hồ sơ để chuyển bản sửa lên máy chủ.

### 1.4. Tra cứu, chỉnh sửa và xuất Excel

Trong **Danh sách hồ sơ**, mở **Bộ lọc**, chọn khoảng ngày tiếp nhận và nhập từ khóa. Có thể lọc thêm theo trạng thái, loại vụ việc, lĩnh vực, địa bàn hoặc người xử lý. Bấm **Xem dữ liệu** để áp dụng. Nếu chưa tìm thấy hồ sơ, bấm **Đặt lại** rồi kiểm tra lại khoảng ngày.

| Công cụ | Cách sử dụng |
|---|---|
| **Xem hồ sơ** | Kiểm tra thông tin, tài liệu và lịch sử. Mở từng dòng trong **Danh sách hồ sơ gửi lại** để xem lý do và hồ sơ liên quan. |
| **Chỉnh sửa** | Bấm biểu tượng bút chì, sửa dữ liệu rồi bấm **Cập nhật**. Bấm **Quay lại** để rời biểu mẫu khi chưa lưu. |
| **Phân loại / xử lý** | Mở trang xử lý của hồ sơ. Với đơn gửi lại, kiểm tra số hồ sơ gốc hiển thị ở đầu trang. |
| **Cột hiển thị** | Bật thêm các cột như **Chỉ huy duyệt**, **Lãnh đạo duyệt**, **Phiếu chuyển đơn số**, **Ngày chuyển đơn**, **Đơn vị chuyển đến** và **Kết quả của đơn vị**. |
| **Xuất Excel** | Kiểm tra bộ lọc và các cột đang hiển thị trước khi xuất. Chọn nơi lưu rồi mở bảng tính để kiểm tra kết quả. |
| **Xóa** và **Thùng rác** | Quản trị viên có thể chuyển hồ sơ vào thùng rác. Để khôi phục, mở **Thùng rác**, tìm theo số hồ sơ hoặc người gửi, chọn đúng dòng rồi bấm **Khôi phục**. |

Khi xóa nhiều hồ sơ, kiểm tra cả các dòng đã chọn ở những trang khác. **Xóa vĩnh viễn** sẽ làm mất khả năng khôi phục hồ sơ từ thùng rác.

## 2. Xử lý hồ sơ

### 2.1. Tìm hồ sơ cần xử lý

Mở **Phân loại & Xử lý**, kiểm tra khoảng ngày tiếp nhận rồi chọn một thẻ thống kê để lọc danh sách. Rê chuột lên biểu tượng **ⓘ** để xem cách tính.

| Thẻ | Khi nào nên dùng |
|---|---|
| **Tất cả** | Xem các hồ sơ còn mở. Muốn tra hồ sơ đã giải quyết, chọn **Đã xử lý**. |
| **Cần phân loại** | Tìm hồ sơ mới tiếp nhận hoặc đang phân loại để giao cán bộ. |
| **Đang xử lý** | Theo dõi hồ sơ đã phân công hoặc đang xác minh. |
| **Chờ bổ sung** | Rà soát hồ sơ đang chờ tài liệu hoặc kết quả. |
| **Sắp đến hạn** và **Quá hạn** | Ưu tiên hồ sơ đến hạn trong 7 ngày tới hoặc đã quá hạn mà chưa hoàn tất. |
| **Mức độ cao** | Lọc các vụ việc nghiêm trọng, rất nghiêm trọng hoặc đặc biệt nghiêm trọng. |
| **Đã xử lý** | Tra cứu hồ sơ đã giải quyết. Thẻ này loại trừ các dòng gửi lại. |

Mở hồ sơ, đối chiếu số hồ sơ, người gửi, người được giao, tài liệu và mốc gần nhất trong lịch sử. Nếu mở từ một đơn gửi lại, hãy kiểm tra thông báo ở đầu trang vì mọi cập nhật sẽ áp dụng cho **hồ sơ gốc**.

### 2.2. Cập nhật theo quy trình 8 bước

Mỗi lần ghi nhận tiến độ, chọn **Trạng thái hiện tại**, kiểm tra **Ngày xử lý** và **Người xử lý**, nhập **Nội dung xử lý** rồi bấm **Cập nhật**. Sau khi lưu, kiểm tra trạng thái và nội dung vừa ghi trong lịch sử.

| Bước | Trạng thái hoặc thao tác | Việc cần thực hiện |
|---|---|---|
| 1. Tiếp nhận | **Mới tiếp nhận** | Kiểm tra thông tin đầu vào, đơn gốc và file kèm theo. |
| 2. Phân loại | **Đang phân loại** | Đối chiếu loại vụ việc, lĩnh vực và mức độ. Ghi nhận hướng xử lý dự kiến. |
| 3. Phân công | **Đã phân công** | Quản trị viên chọn đúng **Người xử lý**, nhập nhiệm vụ được giao và cập nhật. |
| 4. Xác minh | **Đang xác minh** | Ghi rõ việc đã làm, kết quả xác minh và tài liệu còn thiếu. Đính kèm tài liệu thu thập được. |
| 5. Kết quả xử lý ban đầu | **Kết quả xử lý ban đầu** | Ghi kết quả ban đầu. Khi phần mềm hỏi tạo bộ mẫu, chọn **Có** và làm theo mục 2.3. |
| 6. Chuyển cơ quan khác | **Chuyển cơ quan khác** | Khi thực hiện chuyển đơn, chọn **Cơ quan chuyển đến**, ghi nội dung chuyển và bấm **Cập nhật**. |
| 7. Chờ kết quả | **Chờ kết quả** | Theo dõi phản hồi của cơ quan nhận. Khi nhận kết quả, kiểm tra và đính kèm văn bản trả lời. |
| 8. Lưu hồ sơ | **Đã giải quyết** | Nhập kết quả cuối cùng, rà soát file và bấm **Cập nhật**. Tra lại hồ sơ trong thẻ **Đã xử lý**. |

**Sau bước 6**, hệ thống ghi mốc chuyển cùng tên cơ quan nhận và tự chuyển trạng thái sang **Chờ kết quả**. Bạn không cần cập nhật bước 7 lần nữa chỉ để đổi trạng thái. Việc tạo Phiếu chuyển đơn ở bước 5 chưa ghi nhận thao tác chuyển này.

Cán bộ không thể đổi người xử lý hoặc chuyển hồ sơ về hai trạng thái đầu. Nếu không thể cập nhật, kiểm tra tài khoản đang đăng nhập và người được phân công. **Hủy xử lý** và **Quay lại** đều rời màn hình mà không lưu nội dung đang nhập. Hai nút này không hoàn tác cập nhật đã lưu.

### 2.3. Tạo bộ 5 văn bản Word

Ở bước **Kết quả xử lý ban đầu**, nếu hồ sơ còn thiếu mẫu, phần mềm sẽ hỏi có tạo tài liệu hay không. Chọn **Có** để mở biểu mẫu. Chọn **Không** nếu chỉ cần lưu tiến độ lần này.

1. Nhập **Ngày đề đơn** theo ngày ghi trên đơn. Nhập số và ngày của phiếu chuyển đơn đến để lưu vào hồ sơ. Phân biệt các thông tin này với số văn bản đi bên dưới.
2. Đối chiếu tên người gửi, địa chỉ liên hệ, nguồn đơn và tóm tắt nội dung. Nếu sai, sửa thông tin hồ sơ trước khi tạo văn bản.
3. Nhập **Nhận xét**, **Đề xuất**, **Tên đội trưởng** và **Tên lãnh đạo duyệt**. Có thể xuống dòng trong hai ô nội dung. Tên cán bộ đề xuất lấy từ **Người xử lý**.
4. Điền các trường dùng chung một lần. M02–M05 dùng chung cơ quan có thẩm quyền, căn cứ pháp luật, thông tin Chánh Văn phòng và nơi lưu. M04 và M05 dùng chung số phiếu hướng dẫn.
5. Bấm **Xác nhận**, chờ thông báo thành công rồi mở từng file trong danh sách tài liệu để kiểm tra.

| Mẫu | Văn bản | Điểm cần kiểm tra |
|---|---|---|
| M01 | Phiếu đề xuất xử lý đơn | Nơi kính gửi, kết quả xử lý trước đó nếu có, nhận xét, đề xuất và người ký. |
| M02 | Phiếu chuyển đơn | Số trước `/PC-PC01-Đ4`, cơ quan nhận đơn, căn cứ và ý kiến chỉ đạo. |
| M03 | Thông báo về việc chuyển đơn | Số trước `/TB-PC01-Đ4`, tên, địa chỉ, số điện thoại người gửi và cơ quan nhận đơn. |
| M04 | Phiếu hướng dẫn đơn có một nội dung | Số trước `/PHD-PC01-Đ4`, nội dung đơn và nơi hướng dẫn công dân gửi đơn. |
| M05 | Phiếu hướng dẫn đơn có nhiều nội dung | Điền hai dòng nội dung có sẵn. Nếu một dòng có căn cứ hoặc cơ quan khác, mở phần thông tin riêng của dòng đó. |

Phần mềm tạo đủ bộ 5 mẫu và **chỉ bổ sung file còn thiếu**. Nếu đã có file cùng tên, lần tạo sau sẽ giữ nguyên bản đó. Muốn sửa văn bản đã tạo, mở chính file đính kèm và lưu bản chỉnh sửa theo mục 2.4.

Ngày văn bản lấy theo ngày xử lý. Ngày ký duyệt trên M01 để trống cho người ký. Trước khi in hoặc gửi, kiểm tra các chỗ còn trống, ngày tháng, số văn bản, nơi nhận và chữ ký. Chọn đúng văn bản phù hợp với vụ việc, nhất là giữa M04 và M05.

### 2.4. Lưu bản Word đã chỉnh sửa và kiểm tra kết quả

1. Trong danh sách tài liệu, mở file Word cần sửa. Bấm **Ctrl+S** trong Word và đóng file.
2. Quay lại phần mềm, bấm **Lưu bản Word đã chỉnh sửa** cạnh đúng tên file. Với file đã có trên máy chủ, chờ thông báo lưu thành công. Với file vừa thêm, bấm tiếp **Cập nhật** để lưu cùng hồ sơ.
3. Mở lại file từ hồ sơ và kiểm tra phần vừa sửa. Với PDF hoặc ảnh, dùng chức năng xem hoặc tải về. Nút lưu bản chỉnh sửa chỉ có trên file Word.

Nếu không mở hoặc lưu được file, kiểm tra kết nối máy chủ, đóng tài liệu đang mở và kiểm tra dung lượng sau khi sửa. Bản tải về nằm trên máy trạm. Sửa riêng bản tải về không tự cập nhật tài liệu trên máy chủ.

Dữ liệu hồ sơ và tài liệu được lưu tập trung trên Server. Khi cần sao lưu cả hồ sơ và file đính kèm, quản trị viên dùng gói `.qlhbackup`. Bản sao lưu `.db` cũ chỉ chứa cơ sở dữ liệu.
