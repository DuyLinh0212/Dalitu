# Render, Neon và Google Login

Backend nhận trực tiếp `ConnectionStrings__Database` ở dạng PostgreSQL URL của Neon hoặc connection string Npgsql. URL được chuẩn hoá trong ứng dụng, nên có thể dán nguyên giá trị từ Neon vào Render; không commit URL này vào Git.

`render.yaml` dùng nhánh `main` của `DuyLinh0212/Dalitu` cho project **HuTube → Production**. Blueprint dùng lại hai dịch vụ Docker **HuTube** và **HuTube-recommendation-services**, đồng thời khai báo hai Static Site **hutube-web** và **hutube-admin**. Trong Render, kiểm tra phần xem trước của Blueprint để xác nhận hai dịch vụ Docker hiện có được cập nhật theo đúng tên và các site nằm trong cùng môi trường. Nếu đã có Blueprint quản lý dịch vụ, đồng bộ Blueprint hiện có.

| Key Render | Giá trị cần điền |
| --- | --- |
| `ConnectionStrings__Database` | PostgreSQL URL từ Neon |
| `Auth__WebBaseUrl` | Origin User Web chính, hiện là `https://dalitu.app` |
| `Auth__AdminBaseUrl` | Origin Admin Web chính, hiện là `https://hu-tube.vercel.app` |
| `Auth__AllowedOrigins__0` đến `__3` | Các origin Vercel và Render trong Blueprint |
| `Google__ClientId` | OAuth 2.0 **Web client ID** từ Google Cloud Console |
| `CLOUDFLARE_API_TOKEN` | Token chỉ đọc analytics; cần quyền **Account → Account Analytics → Read** để lấy dung lượng bucket R2 |
| `VideoDeletion__PasswordHash` | Bản băm mật khẩu cấp cao do chủ dự án chọn, đặt trên dịch vụ **HuTube** |
| `Email__Host`, `Email__From`, `Email__Username`, `Email__Password` | SMTP production; dùng port 587 mặc định hoặc đổi `Email__Port` theo nhà cung cấp |

`Jwt__SigningKey` được Render tự tạo khi Blueprint được tạo. Các biến `ASPNETCORE_ENVIRONMENT`, JWT issuer/audience, email mode và port HTTP có giá trị sẵn trong Blueprint.

## Mật khẩu xóa vĩnh viễn video

Chạy từ thư mục dự án bằng Windows PowerShell 5.1 hoặc PowerShell 7. Script che mật khẩu khi nhập và chỉ xuất bản băm.

```powershell
& ./scripts/deploy/new-video-deletion-password-hash.ps1
```

Lưu bản băm vào `VideoDeletion__PasswordHash` tại **HuTube → Environment** rồi deploy lại API. Với một dịch vụ đang chạy, thêm biến này trực tiếp trong Dashboard. Sau đó đăng nhập Admin Web bằng tài khoản Super Admin, chọn video qua nhiều trang và nhập mật khẩu cấp cao một lần khi xác nhận. Admin Web tự gửi từng lô và hiển thị tiến độ. Giữ trang mở đến khi hoàn tất. Nếu xóa tệp thất bại, video bị chặn xem và vẫn có mặt trong trang quản trị để thử lại. Lần thử lại dùng các khóa tệp đã lưu, kể cả khi một phần đã được xóa thành công. Thao tác không yêu cầu migration mới.

## Chuyển lưu lượng từ AWS

1. Kiểm tra CI của SHA trên `main`, `/health/live`, `/health` và `/api/v1/system/info` trên API Render, `/health` trên dịch vụ đề xuất, `config.json` và đường dẫn đăng nhập trên hai Static Site. Kiểm tra CORS, đăng nhập, làm mới phiên, đọc và tải video với cấu hình production, thanh toán và thông báo nếu đang sử dụng các tích hợp đó.
2. Để giữ URL cho các ứng dụng đang chạy, thêm custom domain `api.dalitu.app` và `recommendation.dalitu.app` vào hai dịch vụ Docker tương ứng. Sau khi kiểm tra dịch vụ đích, chuyển bản ghi DNS sang đích Render, chờ xác minh TLS rồi kiểm tra lại các hostname chính thức. Với User Web trên Render, thêm `dalitu.app` vào **hutube-web**, cấu hình DNS và dùng `https://api.dalitu.app/api/v1` cho môi trường production để giữ cookie xác thực cùng site. Nếu dùng URL admin mới, cập nhật `Auth__AdminBaseUrl` và `USER_WEB_BASE_URL` theo origin thực tế.
3. Xác minh các URL production đang phục vụ SHA đã kiểm tra. Dừng cơ chế tự triển khai EC2 sau khi lưu lượng đã chuyển và đã kiểm tra phương án rollback DNS.

### Triển khai trên Render Free

- Dùng hai custom domain Render cho `api.dalitu.app` và `recommendation.dalitu.app`. Trong vùng DNS Cloudflare, hai bản ghi này dùng chế độ DNS only. Worker [`deploy/cloudflare/render-web-proxy.mjs`](../../deploy/cloudflare/render-web-proxy.mjs) chuyển tiếp GET và HEAD cho `dalitu.app` và `admin.dalitu.app` đến hai Static Site trên Render, còn `www.dalitu.app` chuyển hướng về `dalitu.app`. Trước khi đổi nameserver tại Name.com, đối chiếu toàn bộ bản ghi đã chuyển sang Cloudflare, kể cả MX, SPF, DKIM và DMARC nếu có.
- Cấu hình User Web và Admin Web dùng `https://api.dalitu.app/api/v1`. User Web dùng `https://recommendation.dalitu.app/api/v1`. Đặt `Auth__WebBaseUrl` và `Auth__AdminBaseUrl` theo hai tên miền web chính, thêm `https://admin.dalitu.app` vào CORS và đặt `USER_WEB_BASE_URL=https://dalitu.app` cho Admin Web.
- Dùng `Email__Mode=GmailApi` và các khóa Gmail trên dịch vụ API. Đưa khóa dịch vụ Firebase vào Secret File `dalitu-fcm.json` trên Render và đặt `Fcm__CredentialsPath=/etc/secrets/dalitu-fcm.json`. Cấu hình khóa tạo phiên, mật khẩu xóa video, SePay và phản hồi khảo sát trước khi đưa API vào production.
- Xác nhận hàng đợi RabbitMQ trên EC2 không còn thông báo chờ. Sau khi cấu hình và kiểm tra Firebase, đặt `RabbitMq__Enabled=false` và `Notifications__ProcessOutboxInPostgres=true` trên dịch vụ API Render. Tiến trình dùng bảng outbox và inbox PostgreSQL hiện có để xử lý thông báo. Thông báo tồn đọng tiếp tục xử lý khi API thức lại.

## Google Cloud Console

Tạo OAuth 2.0 Client ID loại **Web application**, rồi thêm đúng URL User Web vào **Authorized JavaScript origins**. Luồng web dùng Google Identity Services để nhận ID token, vì vậy không cần client secret hay redirect URI. Dán Client ID đó vào `Google__ClientId` của Render. Backend kiểm tra chữ ký token, issuer, expiry, audience và `email_verified`, sau đó phát access/refresh token HuTube riêng.

Ứng dụng Flutter cũng có nút Google. Khi build Android, truyền Web client ID đó làm `GOOGLE_WEB_CLIENT_ID`; Google Console cần thêm Android OAuth client có package name `com.hutube.user_app` và SHA-1/SHA-256 của từng khóa ký (debug, upload/release). Lấy fingerprint local bằng `cd mobile/user-app/android; ./gradlew signingReport`. Khi build iOS, truyền thêm `GOOGLE_IOS_CLIENT_ID`, tạo iOS OAuth client và thêm reversed client ID vào `Info.plist`. Các giá trị này là client ID công khai, không phải Render secret:

```powershell
flutter build apk --dart-define=GOOGLE_WEB_CLIENT_ID='<web-client-id>'
flutter build ipa --dart-define=GOOGLE_WEB_CLIENT_ID='<web-client-id>' --dart-define=GOOGLE_IOS_CLIENT_ID='<ios-client-id>'
```

## Migration Neon

API trên Render kiểm tra migration khi khởi động và áp dụng migration đang chờ bằng `Database__MigrateOnStartup=true`. Luồng này dùng khóa migration của EF Core. Xem xét tương thích với phiên bản API trước khi phát hành migration. Để áp dụng migration thủ công, chạy:

```powershell
$env:ConnectionStrings__Database = '<Neon PostgreSQL URL>'
$env:ASPNETCORE_ENVIRONMENT = 'Staging'
$env:Jwt__SigningKey = '<64+ random characters>'
$env:Auth__WebBaseUrl = 'https://your-user-web.example'
$env:Auth__AdminBaseUrl = 'https://your-admin-web.example'
dotnet backend/src/HuTube.Api/bin/Release/net10.0/HuTube.Api.dll --migrate
```

Render Free chạy bước này trong tiến trình API khi bật `Database__MigrateOnStartup`. Môi trường triển khai dùng bước migration riêng có thể để biến này tắt và chạy lệnh `--migrate` trước khi khởi động API.

## Cloudflare R2 metrics

Trang giám sát đọc mẫu dung lượng theo bucket từ Cloudflare GraphQL Analytics, gồm tổng dung lượng object và metadata, số object, số lượt tải nhiều phần đang chờ và thời điểm đo. Tạo API token giới hạn cho đúng account với quyền **Account → Account Analytics → Read**, rồi đặt token vào `CLOUDFLARE_API_TOKEN` trên Render. Token S3 của R2 (`Storage__R2__AccessKeyId` và `Storage__R2__SecretAccessKey`) chỉ dùng truy cập object, không thay thế token analytics. Cloudflare có thể cập nhật mẫu trễ; dashboard hiển thị thời điểm mẫu gần nhất và cache kết quả trong 5 phút.
