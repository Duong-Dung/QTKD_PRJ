# Hướng dẫn tích hợp E-Sign (TASK-96, TASK-97, TASK-98)

Tài liệu này mô tả chi tiết mô hình dữ liệu, REST API, giao thức Webhook HMAC-SHA256 và thành phần giao diện của phân hệ **Ký điện tử (ESign)** để thành viên Frontend, Notification (`TASK-102`), và Demo/UML (`TASK-114`, `TASK-115`) có thể tích hợp và kiểm thử nhanh chóng.

---

## 1. Quy tắc nghiệp vụ cốt lõi (`PAY-06`, `PAY-07`, `APR-06`)

1. **Tách biệt trạng thái phê duyệt nội bộ và trạng thái phiên ký số (`PAY-06`)**:
   - Trạng thái phê duyệt nội bộ nằm trên `payments.payment_statements.status` (`Draft`, `Calculated`, `Reconciled`, `Submitted`, `Approved`, `Signed`, `Issued`, `Cancelled`, ...).
   - Trạng thái ký điện tử nằm trên bảng riêng `esign.signing_sessions.status` (`varchar(30)`):
     - `Pending`: Đã tạo phiên ký, đang chờ Outbox worker gửi sang nhà cung cấp ký số (ví dụ khi nhà cung cấp tạm gián đoạn).
     - `Signing`: Đã gửi thành công sang nhà cung cấp, đang chờ người ký thực hiện ký và trả webhook.
     - `Signed`: Đã nhận webhook xác nhận ký thành công → tự động cập nhật `PaymentStatement.Status = Signed`.
     - `Failed`: Ký thất bại (lưu `failure_reason`). Trạng thái nội bộ của bảng thanh toán **giữ nguyên `Approved`** để cho phép thử ký lại.
     - `Cancelled`: Người ký hủy phiên ký (lưu `failure_reason`). Trạng thái nội bộ **giữ nguyên `Approved`** để cho phép thử ký lại.
2. **Điều kiện gửi ký (`PAY-06`)**:
   - Chỉ được gửi ký khi `PaymentStatement.Status == Approved`. Mọi trạng thái khác (`Draft`, `Reconciled`, `Submitted`, `Cancelled`, `Signed`, ...) đều bị chặn với HTTP `409 Conflict`.
   - Không cho tạo đồng thời 2 phiên ký đang hoạt động (`Pending` hoặc `Signing`) hoặc gửi lại hồ sơ đã `Signed` (`409 Conflict`).
3. **Webhook bất đồng bộ xác thực HMAC-SHA256 & Idempotent (`APR-06`, `PAY-07`)**:
   - Endpoint `POST /api/v1/esign/webhook` là `[AllowAnonymous]` nhưng bắt buộc kiểm tra chữ ký `X-ESign-Signature: sha256=<lowercase-hex>` theo thuật toán `HMAC-SHA256(secret, rawRequestBody)`. Sai hoặc thiếu chữ ký trả `401 Unauthorized`.
   - Mỗi callback có `eventId` duy nhất, được khóa bằng **Unique Index** trên `esign.esign_webhook_logs(event_id)`. Gửi trùng cùng `eventId` hoặc gửi lại callback vào phiên đã ở trạng thái kết thúc (`Signed`/`Failed`/`Cancelled`) sẽ trả `200 OK` với `isDuplicate: true` và **không làm sai lệch dữ liệu**.
4. **Thử ký lại (`Retry`)**:
   - Chỉ phiên ở trạng thái `Failed` hoặc `Cancelled` mới được gọi `/retry`.
   - Hệ thống tạo một bản ghi `signing_sessions` mới với `attempt_number = previous.attempt_number + 1` và `previous_session_id = previous.id` (giữ nguyên toàn bộ lịch sử các lần ký trước để phục vụ Audit).

---

## 2. Cấu trúc dữ liệu (Schema `esign`)

Migration: [20261229091000_InitialESignSchema.cs](file:///d:/QTKD_Project/src/Modules/ESign/Migrations/20261229091000_InitialESignSchema.cs)

| Bảng | Các cột chính | Ràng buộc & Index |
|---|---|---|
| `esign.signing_sessions` | `id`, `document_id`, `document_type`, `document_code`, `document_hash`, `provider_session_id`, `provider_name`, `signer_name`, `signer_email`, `callback_url`, `status`, `attempt_number`, `previous_session_id`, `sent_at`, `signed_at`, `failure_reason`, `last_webhook_event_id`, `processed_webhook_count`, `created_at`, `updated_at`, `created_by`, `updated_by` | Unique `(document_type, document_id, attempt_number)`, Unique partial `provider_session_id`, Index `(document_id, status)`, CHECK `status IN ('Pending','Signing','Signed','Failed','Cancelled')`, CHECK `attempt_number >= 1` |
| `esign.esign_webhook_logs` | `id`, `event_id`, `session_id` (FK -> `signing_sessions.id`), `reported_status`, `reason`, `payload_json` (`jsonb`), `received_at`, `created_at`, `updated_at` | **UNIQUE index trên `event_id`** (chống xử lý lặp ở tầng DB), Index `(session_id, received_at)` |

---

## 3. Danh sách REST API (`/api/v1/esign`)

Controller: [ESignController.cs](file:///d:/QTKD_Project/src/Modules/ESign/Controllers/ESignController.cs)
DTOs: [ESignDtos.cs](file:///d:/QTKD_Project/src/Modules/ESign/DTOs/ESignDtos.cs)

### 3.1. Gửi bảng thanh toán đi ký điện tử (`TASK-96`)
- **Endpoint**: `POST /api/v1/esign/sessions`
- **Auth**: Bearer JWT (`[Authorize]`)
- **Request Body** (`SendESignRequest`):
```json
{
  "documentId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "documentType": "PaymentStatement",
  "signerName": "Nguyễn Văn Giám Đốc",
  "signerEmail": "director@qtkd.com",
  "callbackUrl": "/api/v1/esign/webhook"
}
```
  - `documentType` mặc định `"PaymentStatement"`, `callbackUrl` tùy chọn (mặc định `/api/v1/esign/webhook`).
- **Response `201 Created`** (`EsignSessionDto`):
```json
{
  "id": "a1b2c3d4-...",
  "documentId": "3fa85f64-...",
  "documentType": "PaymentStatement",
  "documentCode": "TT-2026-0001",
  "documentHash": "e3b0c44298fc1c149afbf4c8996fb924...",
  "providerSessionId": "ESIGN-SIM-9A8B7C6D5E4F",
  "providerName": "QTKD-ESign-Simulator",
  "signerName": "Nguyễn Văn Giám Đốc",
  "signerEmail": "director@qtkd.com",
  "callbackUrl": "/api/v1/esign/webhook",
  "status": 2,
  "statusName": "Signing",
  "attemptNumber": 1,
  "previousSessionId": null,
  "sentAt": "2026-12-29T09:15:00Z",
  "signedAt": null,
  "failureReason": null,
  "lastWebhookEventId": null,
  "processedWebhookCount": 0,
  "createdAt": "2026-12-29T09:15:00Z",
  "updatedAt": "2026-12-29T09:15:00Z"
}
```
- **Lưu ý Outbox khi provider đang gián đoạn**: Nếu nhà cung cấp ký số tạm thời lỗi/ngắt kết nối, API vẫn trả `201 Created` với `statusName: "Pending"`, đồng thời đã ghi message `ESign.SessionRequested` vào bảng `outbox.outbox_messages`. Worker nền sẽ tự retry và chuyển phiên sang `Signing` khi nhà cung cấp hoạt động lại.
- **Mã lỗi**:
  - `404`: Không tìm thấy bảng thanh toán.
  - `422`: Thiếu hoặc sai định dạng `documentId` / `signerName` / `signerEmail`.
  - `409`: Bảng thanh toán chưa ở trạng thái `Approved` (`PAY-06`), hoặc đang có phiên ký `Pending`/`Signing`, hoặc đã `Signed`.

### 3.2. Lấy lịch sử phiên ký theo hồ sơ
- **Endpoint**: `GET /api/v1/esign/documents/{documentId}/sessions?documentType=PaymentStatement`
- **Auth**: Bearer JWT
- **Response `200 OK`**: `EsignSessionDto[]` (sắp xếp mới nhất lên đầu theo `attemptNumber DESC, createdAt DESC`).

### 3.3. Lấy chi tiết một phiên ký
- **Endpoint**: `GET /api/v1/esign/sessions/{id}`
- **Auth**: Bearer JWT
- **Response `200 OK`**: `EsignSessionDto` (hoặc `404`).

### 3.4. Thử ký lại khi phiên trước thất bại hoặc bị hủy (`TASK-97`)
- **Endpoint**: `POST /api/v1/esign/sessions/{id}/retry`
- **Auth**: Bearer JWT
- **Request Body** (`RetryESignRequest`, các trường đều tùy chọn — bỏ trống giữ nguyên thông tin cũ):
```json
{
  "signerName": "Nguyễn Văn Giám Đốc",
  "signerEmail": "director@qtkd.com",
  "callbackUrl": "/api/v1/esign/webhook"
}
```
- **Response `201 Created`**: `EsignSessionDto` mới với `attemptNumber` tăng thêm 1 và `previousSessionId` trỏ về phiên lỗi.
- **Mã lỗi**:
  - `409`: Phiên cũ không ở trạng thái `Failed`/`Cancelled`, bảng thanh toán không còn `Approved`, hoặc đã có phiên mới hơn đang chạy/đã ký.

### 3.5. Webhook nhận kết quả ký từ nhà cung cấp (`TASK-97`)
- **Endpoint**: `POST /api/v1/esign/webhook`
- **Auth**: `[AllowAnonymous]` — **Bắt buộc có header `X-ESign-Signature`**
- **Header**:
  - `Content-Type: application/json`
  - `X-ESign-Signature: sha256=<lowercase_hex_hmac_sha256>`
  - Secret cấu hình tại `ESign:WebhookSecret` (mặc định dev trong [ESignHmacSigner.cs](file:///d:/QTKD_Project/src/Modules/ESign/Services/ESignHmacSigner.cs): `qtkd-esign-hmac-dev-secret-2026`).
- **Payload** (`ESignWebhookPayload`):
```json
{
  "eventId": "evt-20261229-001",
  "sessionId": "a1b2c3d4-...",
  "providerSessionId": "ESIGN-SIM-9A8B7C6D5E4F",
  "status": "Signed",
  "signedAt": "2026-12-29T09:20:00Z",
  "reason": null
}
```
  - Có thể định danh phiên ký bằng `sessionId` **hoặc** `providerSessionId`.
  - Giá trị `status` hợp lệ: `"Signed"`, `"Failed"`, `"Cancelled"`.
  - Khi `status` là `"Failed"` hoặc `"Cancelled"`, bắt buộc truyền `reason` (nếu thiếu trả `422`).
- **Response `200 OK`** (`ESignWebhookResultDto`):
```json
{
  "sessionId": "a1b2c3d4-...",
  "eventId": "evt-20261229-001",
  "sessionStatus": "Signed",
  "isDuplicate": false,
  "message": "Đã cập nhật kết quả ký điện tử sang trạng thái 'Signed'."
}
```
- **Mã lỗi**:
  - `401 Unauthorized`: Thiếu header `X-ESign-Signature` hoặc sai chữ ký HMAC-SHA256.
  - `422 Unprocessable Entity`: Payload JSON lỗi, thiếu `eventId`, `status` không hợp lệ, hoặc thiếu `reason` khi `Failed`/`Cancelled`.
  - `404 Not Found`: Không tìm thấy phiên ký tương ứng.

### 3.6. Endpoint hỗ trợ demo / giả lập Webhook từ UI
- **Endpoint**: `POST /api/v1/esign/sessions/{id}/simulate-callback`
- **Auth**: Bearer JWT
- **Mục đích**: Server tự ký HMAC-SHA256 bằng `ESignOptions.WebhookSecret` và gọi trực tiếp vào `ProcessWebhookAsync` thật để phục vụ demo UI (`TASK-98` / `TASK-114`).
- **Request Body** (`SimulateESignCallbackRequest`):
```json
{
  "status": "Signed"
}
```
  hoặc khi giả lập lỗi:
```json
{
  "status": "Failed",
  "reason": "Chứng thư số hết hạn hoặc người ký từ chối OTP."
}
```

---

## 4. Tích hợp Frontend (`TASK-98`)

Các file đã cài đặt sẵn trong `src/Web`:
- Types: [esign.ts](file:///d:/QTKD_Project/src/Web/src/types/esign.ts)
- API Service: [esignService.ts](file:///d:/QTKD_Project/src/Web/src/services/esignService.ts)
- UI Component: [PaymentESignPanel.tsx](file:///d:/QTKD_Project/src/Web/src/components/PaymentESignPanel.tsx)
- Đã nhúng vào: [ContractPaymentsTab.tsx](file:///d:/QTKD_Project/src/Web/src/components/ContractPaymentsTab.tsx) (hiển thị cả trong trang **Chi tiết Hợp đồng → Tab Thanh toán** lẫn trang **Không gian Thanh toán** [PaymentWorkspacePage.tsx](file:///d:/QTKD_Project/src/Web/src/pages/PaymentWorkspacePage.tsx)).

Cách tái sử dụng `PaymentESignPanel` ở màn hình khác (nếu cần):
```tsx
<PaymentESignPanel
  statementId={statement.id}
  statementNumber={statement.statementNumber}
  statementStatus={statement.statusName}
  onStatementUpdated={reloadStatements}
  onNotify={showToast}
/>
```
