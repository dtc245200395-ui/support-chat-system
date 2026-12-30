# SupportChat — Hệ thống Chat Hỗ trợ Trực tuyến (Đề tài 16)

## 1. Giới thiệu

**SupportChat** là dự án xây dựng **Hệ thống chat hỗ trợ trực tuyến** theo kiến trúc ứng dụng phân tán, phục vụ học tập môn **Phát triển ứng dụng phân tán**.

Hệ thống cho phép khách hàng tạo phiên hỗ trợ, trao đổi trực tiếp theo thời gian thực với nhân viên tư vấn và theo dõi lịch sử, thống kê hội thoại. Các dịch vụ giao tiếp với nhau thông qua **ASP.NET Core (.NET 10)**, **REST API**, **SignalR**, **RabbitMQ**, **Worker Service** và **PostgreSQL** (kèm cơ chế tự động dự phòng cục bộ khi Docker chưa bật).

Mục tiêu của dự án là thực hành các công nghệ và mô hình giao tiếp thường gặp trong hệ thống phân tán.

**Thực hiện:**
- **Sinh viên:** Đỗ Quang Hưng
- **Mã SV:** DTC245200395
- **Lớp:** CNTTK23A
- **GitHub:** https://github.com/dtc245200395-ui/support-chat-system.git

## 2. Kiến trúc hệ thống

```text
Customer Client  <──SignalR (/hubs/chat)──>  Agent Client
                         │
                         ▼
               SupportChat.Api (ChatService) ──► PostgreSQL (hoặc SQLite fallback)
                         │
                         ▼
               RabbitMQ (support-chat.events)
                         │
                         ▼
               SupportChat.HistoryWorker ──────► Lưu lịch sử, thống kê & Audit Trail
```

## 3. REST API chính

| Method | Endpoint | Mô tả |
|---|---|---|
| `POST` | `/conversations` | Tạo phiên hỗ trợ mới (`Waiting`) |
| `GET` | `/conversations?status=&search=` | Danh sách phiên hỗ trợ (lọc theo `Waiting`, `Active`, `Closed`) |
| `GET` | `/conversations/{id}` | Chi tiết phiên, người tham gia, tin nhắn và lịch sử/thống kê từ History Worker |
| `GET` | `/conversations/{id}/messages` | Danh sách tin nhắn theo thứ tự thời gian |
| `POST` | `/conversations/{id}/join` | Nhân viên tham gia phiên (`Waiting` → `Active`) |
| `POST` | `/conversations/{id}/messages` | Gửi tin nhắn qua REST (đồng bộ SignalR & RabbitMQ) |
| `POST` | `/conversations/{id}/close` | Đóng phiên (`Closed`) và phát sự kiện kết thúc |
| `GET` | `/conversations/{id}/history` | Tra cứu thống kê & audit trail do History Worker xử lý |

## 4. Chạy dự án

### 1. Chạy hạ tầng PostgreSQL & RabbitMQ (khuyến nghị khi đã bật Docker Desktop)
```powershell
docker compose up -d postgres rabbitmq
```
- PostgreSQL: `localhost:5432` (`supportchat` / `supportchat_password`)
- RabbitMQ AMQP: `localhost:5672` (`guest` / `guest`)
- RabbitMQ Management UI: http://localhost:15672

### 2. Chạy Chat API và History Worker
```powershell
# Terminal 1: API + Web UI + SignalR Hub
dotnet run --project src/SupportChat.Api --urls http://localhost:5023

# Terminal 2: History Worker Service
dotnet run --project src/SupportChat.HistoryWorker
```

Truy cập:
- **Giao diện Web (Khách hàng / Nhân viên / Lịch sử)**: http://localhost:5023
- **Swagger API Docs**: http://localhost:5023/swagger

### 3. Chạy kiểm thử tự động
```powershell
dotnet test SupportChat.slnx
```
