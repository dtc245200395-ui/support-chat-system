# Đề tài 16 — Hệ thống Chat Hỗ trợ Trực tuyến (Môn Hệ thống phân tán)

Hệ thống chat hỗ trợ trực tuyến giữa **Khách hàng (Customer)** và **Nhân viên tư vấn (Agent)** theo kiến trúc hướng sự kiện (Event-Driven Architecture):
- **Luồng Realtime**: ASP.NET Core **SignalR Hub** phân nhóm kết nối theo từng phiên chat (`conversation-{id}`).
- **Luồng Hậu kỳ (Asynchronous Processing)**: **Chat Service** phát sự kiện vào **RabbitMQ**; **History Worker** tiêu thụ sự kiện độc lập ngoài luồng realtime để lưu lịch sử tin nhắn và tổng hợp thống kê vào **PostgreSQL**.

---

## 1. Kiến trúc hệ thống

```text
Customer Client  <--->  SignalR Hub (Groups: conversation-{id})  <--->  Agent Client
                                   |
                                   v
                     Chat Service (REST API)  --->  PostgreSQL (conversations, participants)
                                   |
                                   v
                 RabbitMQ (Topic Exchange + DLQ)  --->  History Worker (Idempotent Consumer)
                                                                  |
                                                                  v
                                                    PostgreSQL (messages, conversation_histories, processed_events)
```

### Cấu trúc Solution (.NET 10)
- `src/SupportChat.Contracts`: Định nghĩa các sự kiện tích hợp RabbitMQ (`ConversationCreatedEvent`, `AgentJoinedEvent`, `MessageSentEvent`, `ConversationClosedEvent`) và cấu hình Exchange/Queue/RoutingKey.
- `src/SupportChat.Data`: EF Core DbContext & Entities cho PostgreSQL (`conversations`, `participants`, `messages`, `conversation_histories`, `processed_events`).
- `src/SupportChat.Api`: Chat Service + REST API + SignalR Hub (`/hubs/chat`) + RabbitMQ Publisher + giao diện Web demo (`Customer Client`, `Agent Client`, `History Lookup`).
- `src/SupportChat.HistoryWorker`: Worker Service độc lập lắng nghe queue `support_chat.history.queue`, lưu tin nhắn và cập nhật thống kê hội thoại bất đồng bộ.
- `tests/SupportChat.Tests`: Bộ kiểm thử tự động (xUnit) kiểm chứng toàn bộ luồng REST + SignalR Group isolation + RabbitMQ decoupling + Idempotency + State Machine.

---

## 2. Tại sao chọn PostgreSQL cho môn Hệ thống phân tán?

Khi bảo vệ đồ án, đây là các lý do thuyết phục để giải thích lựa chọn **PostgreSQL**:

1. **Hỗ trợ đa dịch vụ truy cập đồng thời (MVCC)**:
   - Không giống SQLite (file-based, khóa ghi toàn file, không phù hợp khi `Chat Service` và nhiều replica của `History Worker` cùng ghi đồng thời từ các container khác nhau), PostgreSQL là CSDL client-server hỗ trợ MVCC giúp đọc/ghi song song không block lẫn nhau.
2. **Đảm bảo tính nhất quán ACID & Kiểm soát tranh chấp (Optimistic Concurrency)**:
   - Vòng đời phiên chat (`Waiting -> Active -> Closed`) đòi hỏi tính nhất quán chặt chẽ. Bảng `conversations` sử dụng `ConcurrencyStamp` (Optimistic Concurrency Token) để ngăn chặn tình huống 2 nhân viên cùng bấm tiếp nhận 1 phiên `Waiting` tại cùng một thời điểm (người thứ 2 nhận lỗi `409 Conflict`).
3. **Hỗ trợ Idempotent Consumer cho cơ chế At-Least-Once Delivery của RabbitMQ**:
   - Trong hệ thống phân tán dùng RabbitMQ, một message có thể bị gửi lại (redeliver) nếu worker crash trước khi kịp gửi `ACK`.
   - `History Worker` ghi `ChatMessage` + cập nhật `ConversationHistory` + chèn `EventId` vào bảng `processed_events` (khóa chính `UNIQUE`) trong **cùng một giao dịch ACID**, đảm bảo dù sự kiện đến 2 lần thì tin nhắn và bộ đếm thống kê chỉ được lưu **đúng 1 lần**.
4. **Nhẹ, chuẩn container và dễ triển khai khi thi**:
   - `postgres:16-alpine` chỉ chiếm vài chục MB RAM (nhẹ hơn nhiều so với SQL Server cần >= 2GB RAM), khởi chạy trong vài giây với Docker Compose.

*(Mở rộng khi giảng viên hỏi về Scale lớn: có thể bổ sung **Redis Backplane** cho SignalR khi scale nhiều node `SupportChat.Api`, và tách riêng DB hoặc chuyển bảng `messages` sang **MongoDB/Cassandra** theo mô hình Polyglot Persistence/CQRS).*

---

## 3. Đối chiếu đầy đủ yêu cầu đề bài

| Yêu cầu đề bài | Thành phần đáp ứng |
|---|---|
| 1. Tạo phiên hỗ trợ mới & cho phép nhân viên tham gia | `POST /conversations`, `POST /conversations/{id}/join`, SignalR `JoinConversationAsAgent` |
| 2. Gửi và nhận tin nhắn thời gian thực bằng SignalR | `ChatHub.SendMessage` -> broadcast `ReceiveMessage` tức thì không chờ ghi DB |
| 3. Phân nhóm kết nối theo từng phiên chat | SignalR Group `conversation-{id}` + nhóm `agents-lobby` cho hàng đợi nhân viên |
| 4. Chat Service phát sự kiện tin nhắn vào RabbitMQ | `ChatService.DispatchRealtimeMessageAsync` -> Topic Exchange `support_chat.events` (`chat.message.sent`) |
| 5. History Worker nhận sự kiện và lưu/cập nhật lịch sử | `HistoryConsumerWorker` + `HistoryEventProcessor` lưu `messages` và tổng hợp `conversation_histories` |
| 6. Quản lý trạng thái `Waiting`, `Active`, `Closed` | State machine trong `ChatService` (từ chối nhận phiên đã `Active`/`Closed`, từ chối gửi tin khi `Closed`) |
| 7. Đóng phiên hỗ trợ và phát sự kiện kết thúc phiên | `POST /conversations/{id}/close` -> chuyển `Closed` + phát `ConversationClosedEvent` (`chat.conversation.closed`) |
| 8. Tra cứu lịch sử hội thoại đã kết thúc qua REST API | `GET /conversations?status=Closed`, `GET /conversations/{id}`, `GET /conversations/{id}/messages` + trang `/history.html` |

### Danh sách REST API
- `POST /conversations` — Tạo phiên hỗ trợ mới (`Waiting`)
- `GET /conversations` — Lấy danh sách phiên (hỗ trợ lọc `?status=Waiting|Active|Closed`)
- `GET /conversations/{id}` — Xem chi tiết phiên, người tham gia và thống kê lịch sử
- `GET /conversations/{id}/messages` — Tra cứu lịch sử tin nhắn đã lưu bởi History Worker
- `POST /conversations/{id}/join` — Nhân viên tham gia phiên (`Waiting -> Active`)
- `POST /conversations/{id}/close` — Đóng phiên (`Closed`) và phát sự kiện kết thúc vào RabbitMQ
- `GET /health` — Kiểm tra trạng thái sống của service

---

## 4. Hướng dẫn chạy hệ thống

### Cách 1: Chạy trọn bộ bằng Docker Compose (Khuyên dùng khi đi thi)
Đảm bảo **Docker Desktop** đang mở, sau đó chạy lệnh tại thư mục gốc dự án:

```bash
docker compose up --build
```

Để chứng minh khả năng **scale ngang Worker** (Competing Consumers + QoS Prefetch):
```bash
docker compose up --build --scale history-worker=2
```

Sau khi khởi chạy thành công:
- **Trang tổng quan & điều hướng**: http://localhost:5080
- **Giao diện Khách hàng (Customer Client)**: http://localhost:5080/customer.html
- **Giao diện Nhân viên (Agent Client)**: http://localhost:5080/agent.html
- **Trang tra cứu lịch sử (History Lookup)**: http://localhost:5080/history.html
- **OpenAPI Spec**: http://localhost:5080/openapi/v1.json
- **RabbitMQ Management UI**: http://localhost:15672 (Tài khoản: `guest` / `guest`)

### Cách 2: Chạy trực tiếp bằng .NET CLI (khi đã có PostgreSQL + RabbitMQ)
```bash
# Khởi chạy chỉ hạ tầng DB + RabbitMQ
docker compose up -d postgres rabbitmq

# Terminal 1: Chạy Chat API + SignalR Hub
dotnet run --project src/SupportChat.Api

# Terminal 2: Chạy History Worker
dotnet run --project src/SupportChat.HistoryWorker
```

### Chạy bộ Test tự động
```bash
dotnet test
```

---

## 5. Kịch bản Demo ăn điểm khi thi / bảo vệ

1. **Bước 1 — Luồng chuẩn End-to-End**:
   - Mở 2 cửa sổ trình duyệt song song: `/customer.html` (trái) và `/agent.html` (phải).
   - Bên Khách hàng: bấm **Tạo phiên hỗ trợ** -> Trạng thái `Waiting`, bên Nhân viên tự động hiện phiên mới nhờ SignalR `agents-lobby`.
   - Bên Nhân viên: chọn phiên -> bấm **Tiếp nhận phiên** -> Trạng thái đổi thành `Active` ở cả 2 bên.
   - Hai bên nhắn tin qua lại -> Tin nhắn đến tức thì qua SignalR Group `conversation-{id}`.
   - Mở `/customer.html` ở tab thứ 3 tạo phiên thứ 2 -> Gửi tin nhắn ở phiên 2, chứng minh **không rò rỉ** sang phiên 1 (cô lập nhóm SignalR).
2. **Bước 2 — Chứng minh tách luồng Realtime và chịu lỗi (Fault Tolerance — Điểm cộng Hệ thống phân tán!)**:
   - Dừng riêng `history-worker`:
     ```bash
     docker compose stop history-worker
     ```
   - Tiếp tục chat qua lại giữa Khách hàng và Nhân viên -> **Chat realtime vẫn hoạt động bình thường không gián đoạn!**
   - Mở RabbitMQ Management UI (`http://localhost:15672`) -> Tab **Queues** -> `support_chat.history.queue` -> Cho giảng viên thấy số tin nhắn đang nằm chờ an toàn trong hàng đợi (**Ready > 0**).
   - Khởi động lại `history-worker`:
     ```bash
     docker compose start history-worker
     ```
   - Hàng đợi lập tức giảm về `0` và toàn bộ tin nhắn đã được lưu đầy đủ vào PostgreSQL!
3. **Bước 3 — Đóng phiên & Tra cứu lịch sử**:
   - Bên Nhân viên bấm **Đóng phiên hỗ trợ** -> Cả 2 bên nhận thông báo `Closed` và bị khóa ô nhập tin nhắn.
   - Mở `/history.html` -> Xem danh sách phiên `Closed`, bấm vào phiên vừa chat để xem đầy đủ nội dung tin nhắn (có cả giờ gửi `SentAt` và giờ worker lưu `PersistedAt`), danh sách người tham gia, thời gian chờ và tổng thời lượng.

---

## 6. Bộ câu hỏi vấn đáp thường gặp (Q&A)

1. **Tại sao không lưu tin nhắn trực tiếp vào DB ngay trong SignalR Hub?**
   - Vì luồng chat realtime cần độ trễ thấp nhất. Nếu ghi DB trực tiếp trong Hub, khi DB chậm hoặc quá tải sẽ làm nghẽn toàn bộ kết nối WebSocket. Tách bằng RabbitMQ giúp luồng realtime luôn phản hồi tức thì, còn RabbitMQ đóng vai trò bộ đệm (buffer) chống quá tải (load leveling) cho `History Worker`.
2. **Nếu RabbitMQ gửi trùng 1 message cho History Worker thì sao?**
   - Hệ thống cài đặt mô hình **Idempotent Consumer**: mỗi sự kiện có `EventId` (GUID) duy nhất. Trước khi lưu, worker kiểm tra bảng `processed_events` và lưu `ChatMessage` + cập nhật `ConversationHistory` + `ProcessedEvent` trong cùng một transaction ACID. Do đó dữ liệu không bao giờ bị trùng lặp.
3. **Nếu một message bị lỗi định dạng JSON hoặc xử lý lỗi liên tục thì sao?**
   - Queue `support_chat.history.queue` được gắn **Dead-Letter Exchange (`support_chat.dlx`)** và **Dead-Letter Queue (`support_chat.history.dlq`)**. Message lỗi JSON sẽ bị `BasicNack(requeue: false)` để đẩy sang DLQ kiểm tra sau, tránh vòng lặp vô hạn làm tắc nghẽn queue chính (poison message).
4. **Nếu 2 nhân viên bấm nhận cùng 1 phiên `Waiting` ở cùng 1 mili-giây thì giải quyết thế nào?**
   - Entity `Conversation` sử dụng `ConcurrencyStamp` (Optimistic Concurrency Control trong EF Core). Nhân viên lưu trước thành công; nhân viên thứ 2 gặp `DbUpdateConcurrencyException` và nhận HTTP `409 Conflict`.
5. **Nếu hệ thống có nhiều người dùng và cần chạy nhiều instance `SupportChat.Api` thì SignalR có bị mất đồng bộ không?**
   - Hiện tại 1 node `SupportChat.Api` quản lý SignalR Group trong bộ nhớ. Khi scale ngang lên nhiều node API phía sau Load Balancer, chỉ cần gắn thêm **Redis Backplane** (`AddStackExchangeRedis`) cho SignalR để đồng bộ broadcast nhóm giữa các node API.
