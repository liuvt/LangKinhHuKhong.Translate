# Lăng Kính Hư Không Studio — Dịch Truyện Trung ⇒ Việt (.NET 9 WPF)

Ứng dụng Windows Desktop (`.NET 9 WPF`) chuyên dịch tiểu thuyết / truyện chữ tiếng Trung sang tiếng Việt văn học mượt mà theo hồ sơ văn phong DNA, tự động quản lý **Sổ Nhân Vật**, **Biên Niên Sử Mạch Truyện**, lưu tạm từng phần và chia tải nhiều tài khoản AI.

## Tính năng chính

- **Dịch truyện chữ văn học thuần túy:** Chuyển mạch văn phong, nối đoạn và chuyển không gian/thời gian tự nhiên bằng lời dẫn văn học Việt; xuất file truyện chuẩn Markdown (`*.vi.md`).
- **Quản lý Chương & Kiểm Mạch 2 Chiều (`Chương N-1 ↔ Chương N ↔ Chương N+1`):**
  - Hiển thị trực quan trạng thái từng chương: `🟢 Hoàn thành`, `🟡 Lưu tạm (dở phần)`, `🔴 Lỗi / Thiếu chữ`, `⚪ Chưa dịch`.
  - Hỗ trợ dịch bù phần đang dở hoặc tích chọn dịch lại riêng lẻ các chương bất kỳ kèm tự động bơm ngữ cảnh mép nối hai đầu.
- **2 Hồ sơ Tri thức Sống tự cập nhật qua từng chương:**
  - `*.characters.md` (**Sổ Nhân Vật**): Tự động tích lũy danh sách `Tiếng Trung ⇒ Tiếng Việt`, cộng dồn **số lần gọi/nhắc** và phát hiện cảnh báo khi **tác giả viết nhầm chữ đồng âm / sai 1 chữ Hán** để tránh lầm nhân vật.
  - `*.storyline.md` (**Biên Niên Sử Mạch Truyện**): Tự động lưu tóm tắt diễn biến từng chương và các đoạn văn kết chương cuối cùng để khi thêm chương mới lẻ vào hôm sau vẫn giữ liền mạch 100%.
- **Hồ 5–10 Tài Khoản / Model (Round-Robin):** Hỗ trợ chia tải xoay vòng trên `Google Gemini Free`, `OpenRouter (:free)`, `Groq Cloud Free`, `DeepSeek Official`, và `Custom Ollama / Colab URL`.

## Cấu trúc dự án

- `src/LangKinhHuKhong.Desktop` — Ứng dụng giao diện Windows WPF & Engine dịch truyện.
- `tests/LangKinhHuKhong.Tests` — Bộ kiểm thử tự động xUnit.
- `dna/DNA_STYLE_DOC_SI_V1.2.md` — Quy chuẩn dịch thuật & chuyển mạch văn phong tiếng Việt.
- `appsettings.example.json` — Mẫu cấu hình (file `appsettings.json` chứa API Key thực tế đã được chặn trong `.gitignore`).

## Chạy ứng dụng & Kiểm thử

```powershell
# Build & chạy kiểm thử tự động
dotnet build LangKinhHuKhong.Translate.sln
dotnet test LangKinhHuKhong.Translate.sln

# Khởi chạy giao diện Desktop Studio
dotnet run --project src/LangKinhHuKhong.Desktop
```
