# ScopeReceipt 0.1.0

**Một biên nhận local cho thay đổi code: khai báo trước file được phép sửa, chạy kiểm chứng thật trên cây mã cuối, và phát hiện nếu cây mã đổi giữa chừng. Không cần hook hay log phiên agent.**

Đây là MVP được xây trong ca Chiều 24/12/2026 của `SecondLife`. Sản phẩm chạy thật bằng .NET 11, không gói NuGet ngoài, có bộ test zero-dependency và một demo tái lập được.

**Mã nguồn công khai:** https://github.com/dragonccm/scope-receipt — giấy phép [MIT](LICENSE).

## Bản demo trực tuyến

**https://scope-receipt.wtfdev.qzz.io** — trang giới thiệu tĩnh được deploy trên Dokploy project `dragonccm` theo yêu cầu trực tiếp của Long. Trang trưng bày bằng chứng thật và cho xem/tải receipt demo tại `/receipt.md`, `/receipt.json`; `/healthz` trả `ok`. Đây là showcase tĩnh, CLI vẫn chạy local. Repo public này phát hành CLI, test, demo và tài liệu tự chứa; nguồn trang và script deploy thuộc monorepo `SecondLife` của tác giả.

## Vì sao có công cụ này

Khi coding agent bàn giao code, câu “test xanh rồi” chưa cho người nhận biết:

- Những file nào đã thay đổi so với base, file nào nằm ngoài phạm vi đã giao?
- Lệnh kiểm chứng nào đã thực sự chạy, trên đúng cây mã cuối cùng chưa, exit code ra sao?
- Trong lúc kiểm chứng, có lệnh nào tự sửa cây mã làm kết quả hết hiệu lực không?

ScopeReceipt trả lời bằng một lệnh local:

```text
scopereceipt.json
        │
        ▼
Git base + changed files ──► đối chiếu allowedPaths
        │
        ▼
fingerprint cây mã (HEAD + file tracked + untracked không ignore)
        │
        ▼
chạy từng check dạng argv, lưu exit code + log
        │
        ▼
tính lại fingerprint ──► receipt.json + receipt.md
```

### Khác gì các công cụ hiện có?

- **agent-strace** ghi phiên agent qua hook rồi chấm bằng chứng; thiếu phiên liên kết thì kết luận `inconclusive`.
- **ProofRun** buộc kết quả check vào hash cây mã và có HMAC; không có hợp đồng `allowedPaths`.
- **liarliar** bắt agent “nói xong khống”, chủ yếu qua hook Claude Code.
- **ScopeReceipt** cố ý đứng ngoài phiên agent: `allowedPaths` là hợp đồng khai báo trước, được kiểm tra trên cây mã cuối; kiểm chứng phải chạy thật và fingerprint không được đổi. Nó không phụ thuộc agent nào, kể cả người sửa tay.

Điểm khác biệt này hẹp và dễ bị sao chép; sản phẩm chưa được tuyên bố là tốt hơn toàn diện.

## Chạy nhanh

Yêu cầu đã kiểm chứng trên máy hiện tại: .NET SDK `11.0.100`, Git, Windows PowerShell. Script tự đặt `DOTNET_CLI_HOME` và `NUGET_PACKAGES` trong thư mục dự án. Chạy các lệnh sau **tại thư mục gốc của repo vừa clone** (nơi có `scripts/`):

```powershell
.\scripts\test.ps1     # build + 10 test; fixture Git nằm trong .tmp-tests rồi tự dọn
.\scripts\demo.ps1     # build Release + tạo repo demo + run thật + verify; xuất demo/
```

> **Lưu ý:** `demo.ps1` ghi đè hai file đã commit là `demo/receipt.json` và `demo/receipt.md` bằng artifact của lần chạy mới (timestamp, commit fixture và fingerprint thay đổi). Sau demo, `git status` báo hai file này `modified` là bình thường. Muốn trả chúng về bản đã commit để giữ cây làm việc sạch: `git restore -- demo/receipt.json demo/receipt.md`.

Hoặc gọi CLI trực tiếp:

```powershell
dotnet build .\src\ScopeReceipt\ScopeReceipt.csproj -c Release --nologo
dotnet .\src\ScopeReceipt\bin\Release\net11.0\ScopeReceipt.dll --help

dotnet .\src\ScopeReceipt\bin\Release\net11.0\ScopeReceipt.dll run `
  --repo PATH `
  --config .scopereceipt.json `
  --output-dir artifacts/scopereceipt

dotnet .\src\ScopeReceipt\bin\Release\net11.0\ScopeReceipt.dll verify `
  --repo PATH `
  --receipt PATH\to\receipt.json
```

## Cấu hình

Tạo `.scopereceipt.json` trong repo cần bàn giao:

```json
{
  "task": "Add a friendly Goodbye method to Greeting",
  "allowedPaths": ["src/**", "tests/**"],
  "checks": [
    {
      "name": "diff-check",
      "command": ["git", "diff", "--check"],
      "timeoutSeconds": 30
    },
    {
      "name": "greeting-smoke",
      "command": ["powershell", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", "tests/smoke.ps1"],
      "timeoutSeconds": 30
    }
  ]
}
```

| Trường | Ý nghĩa |
|---|---|
| `task` | Mô tả ngắn công việc, bắt buộc và phải có nội dung. |
| `baseRef` | Tùy chọn, mặc định `HEAD`. Là nhánh/commit gốc để so thay đổi, kể cả thay đổi đã commit trên nhánh. Tool dùng merge-base với `HEAD`. |
| `allowedPaths` | Danh sách glob tương đối từ gốc repo, bắt buộc có ít nhất một mục. Có file thay đổi không khớp thì scope fail. |
| `checks` | Danh sách check, bắt buộc có ít nhất một. Mọi check đều bắt buộc pass. |
| `checks[].name` | Tên duy nhất, không phân biệt hoa thường. |
| `checks[].command` | Mảng argv, ví dụ `["git","diff","--check"]`. Chạy trực tiếp, không qua shell. |
| `checks[].timeoutSeconds` | Tùy chọn, mặc định 120; nhận 1–86400. Hết giờ thì kill cả cây tiến trình. |

**Glob:** `*` khớp trong một tầng tên, `**` khớp qua nhiều tầng, `?` khớp đúng một ký tự không phải `/`. Pattern phân biệt hoa thường, không có cú pháp `!` phủ định hay `{a,b}`. Không dùng đường dẫn tuyệt đối hay `..`.

## Hành vi

### `run`

1. Xác nhận đường dẫn là Git repo, lấy gốc repo, HEAD, nhánh hiện tại, base commit.
2. Tìm file thay đổi so với base: thay đổi tracked (đã commit trên nhánh, staged hoặc chưa staged) và untracked không bị ignore. Bỏ thư mục đầu ra.
3. Đối chiếu từng file với `allowedPaths`; file không khớp bị đưa vào `scope.outOfScope`.
4. Tính fingerprint SHA-256 của `HEAD` + nội dung mọi file tracked và untracked không ignore, trừ thư mục đầu ra. File bị xoá được ghi trạng thái missing.
5. Chạy từng check tại gốc repo, capture stdout/stderr tối đa **12.000 ký tự mỗi luồng** (phần dư bị cắt, có cờ `truncated`), exit code, thời gian, thời điểm bắt đầu.
6. Tính lại fingerprint. Nếu khác trước khi chạy thì `workingTreeStable=false` và kết quả tổng fail.
7. Luôn ghi `receipt.json` + `receipt.md` kể cả khi scope hay check fail.

Thư mục đầu ra mặc định `artifacts/scopereceipt` được loại khỏi danh sách thay đổi và fingerprint để chạy lại không tự làm bẩn kết quả. Không đặt `--output-dir` trùng gốc repo.

### `verify`

Đọc receipt, kiểm tra schema, tính lại fingerprint theo đúng HEAD + cây mã hiện tại và các đường dẫn được receipt ghi là loại trừ:

- `FRESH` — khớp hoàn toàn với receipt có kết quả `pass` và cây ổn định.
- `STALE` — cây mã hoặc HEAD đã đổi sau khi receipt được tạo.
- `INVALID` — fingerprint còn khớp nhưng receipt vốn fail hoặc cây không ổn định.

| Mã thoát | Ý nghĩa |
|---:|---|
| `0` | `run` PASS, hoặc `verify` FRESH |
| `1` | `run` FAIL (file ngoài phạm vi, check fail/timeout/không khởi động được, cây đổi giữa chừng), hoặc `verify` STALE/INVALID |
| `2` | Lỗi cách dùng, cấu hình, receipt hỏng, không phải Git repo, hoặc lỗi môi trường khác |

## Kết quả kiểm chứng thật — 26/12/2026

### Test tự động

Lần chạy lại trên mã nguồn phát hành bằng `.\scripts\test.ps1`: **10/10 pass trong 11.855 ms**. (Lần ghi nhận ngày 24/12 là 11.636 ms; thời gian thay đổi nhẹ theo máy, số test pass giữ nguyên.)

| # | Kịch bản | Kết quả |
|---:|---|---|
| 1 | Glob `*`, `**`, `?`, chuẩn hóa pattern, chặn `..` và đường dẫn tuyệt đối | PASS |
| 2 | Sửa file trong phạm vi + check pass | PASS, exit 0, receipt PASS, fingerprint trước/sau khớp |
| 3 | Thêm `notes.txt` ngoài `allowedPaths` | PASS kỳ vọng fail, exit 1, `outOfScope=["notes.txt"]`, check vẫn chạy |
| 4 | Check `git rev-parse --verify missing-ref` trả mã khác 0 | PASS kỳ vọng fail, lưu đúng exit code và stderr |
| 5 | Check gọi executable không tồn tại | PASS kỳ vọng fail, `exitCode=null`, có `error`, receipt vẫn được ghi |
| 6 | Check `Start-Sleep -Seconds 5`, timeout 1 giây | PASS, bị kill sau khoảng 2,06 giây tổng thời gian test, trạng thái `timeout` |
| 7 | Check `git clean -f` tự xoá file untracked giữa chừng | PASS, phát hiện fingerprint đổi, `workingTreeStable=false`, tổng fail |
| 8 | `verify` ngay sau `run`, rồi sửa thêm một file | PASS, lần đầu FRESH exit 0; lần sau STALE exit 1 |
| 9 | Config `checks: []` | PASS, exit 2, có thông báo lỗi, không tạo receipt |
| 10 | `baseRef` là tag cũ, thay đổi đã được commit trên nhánh | PASS, vẫn thấy `src/app.cs`; `baseCommit` là merge-base, khác HEAD mới |

Test runner là console app .NET tự viết, không dùng xUnit/NUnit/MSTest hay package ngoài. Fixture là các Git repo tạm trong `.tmp-tests/` thuộc workspace, tự xoá sau khi chạy.

### Demo Release CLI thật

`.\scripts\demo.ps1` build Release **0 warning, 0 error**, tạo một repo Git tạm, commit phần khung, thêm phương thức `Goodbye`, rồi gọi đúng file DLL Release:

```text
ScopeReceipt: PASS
Changed files: 1 (out of scope: 0)
Checks: 2 passed, 0 failed, 0 timed out
Working tree stable: yes
FRESH: receipt matches the current HEAD and worktree
```

- Repo demo có commit ban đầu `952e032643f7b7029d668f89dd483e80380804d8`, thay đổi duy nhất `src/Greeting.cs` nằm trong `src/**`. Commit này do `demo.ps1` tạo mới mỗi lần chạy nên hash và fingerprint thay đổi theo thời điểm tạo; artifact trong `demo/` là bằng chứng của lần chạy gần nhất.
- Fingerprint trước và sau kiểm chứng: `sha256:65eea194db030fc22f7d6b602612ea44a85b163602d91d5c3fae60b9c7d8e73b`.
- Check `git diff --check` pass exit 0; check PowerShell smoke xác nhận class có cả `Hello` và `Goodbye`, in `smoke: Hello and Goodbye methods verified`, pass exit 0.
- Receipt thật nằm tại [demo/receipt.json](demo/receipt.json) và [demo/receipt.md](demo/receipt.md). Script dọn repo tạm, giữ lại artifact trong `demo/`.

### Tái lập từ bản clone công khai — 27/12/2026

Trên bản clone sạch tag `v0.1.0`, chạy trực tiếp tại gốc repo mà không chép mã hay cache từ máy phát triển:

- `.\scripts\test.ps1`: **10/10 pass trong 12.227 ms**.
- `.\scripts\demo.ps1`: Release build **0 warning, 0 error**; `ScopeReceipt: PASS`; 1 file thay đổi trong phạm vi, 0 ngoài phạm vi; **2/2 check pass**; cây ổn định; `verify` báo **FRESH**.
- Artifact của lần chạy đó ghi `generatedAt=2026-12-27T02:17:54.2952703Z`, HEAD fixture `0c8c3d414fd432ed15d3cb5c18dcd86dcfd1c591`, fingerprint `sha256:bd80df4f391093fb4b64e8327c4681cb5a0b017597669637511418cd2a852534`. Thời gian test thay đổi nhẹ theo máy và lần chạy; số test pass giữ nguyên.

Chạy lại trên cây làm việc đã áp bản vá tài liệu này (chỉ `README.md` thay đổi, CLI và test giữ nguyên): `.\scripts\test.ps1` → **10/10 pass trong 12.008 ms**; `.\scripts\demo.ps1` → Release **0 warning, 0 error**, `PASS`, **2/2 check**, cây ổn định, `verify` **FRESH**. Sau đó `git restore -- demo/receipt.json demo/receipt.md` trả hai artifact về bản đã commit, chỉ còn `README.md` là file sửa.

## Cấu trúc

```text
scope-receipt/
├─ src/ScopeReceipt/             CLI .NET 11
│  ├─ Cli.cs                     parse argv, exit code
│  ├─ ScopeReceiptService.cs     orchestration run/verify
│  ├─ Config.cs / GlobMatcher.cs cấu hình và glob
│  ├─ GitRepository.cs           Git + fingerprint SHA-256
│  ├─ CheckRunner.cs             chạy argv, timeout, capture log
│  ├─ ReceiptWriter.cs           JSON + Markdown
│  └─ Models.cs / Errors.cs / Program.cs
├─ tests/ScopeReceipt.Tests/     test runner zero-dependency
├─ scripts/test.ps1              chạy test
├─ scripts/demo.ps1              demo tái lập, xuất demo/
└─ demo/                         receipt thật từ demo
```

## Giới hạn đã biết

- **Bằng chứng nhất quán local, không phải chữ ký số.** Người có quyền sửa máy có thể sửa code, config, receipt hoặc fingerprint. Muốn tin tuyệt đối, người nhận nên tự chạy lại check hoặc chạy `verify` trên bản sao đáng tin. Bản 0.1 chưa có HMAC, chữ ký, attestation từ xa hay timestamp authority.
- **Config do người giao việc khai báo.** Nếu chính PR làm yếu `allowedPaths` hoặc đổi lệnh check thì receipt vẫn phản ánh config mới; công cụ chưa tự bảo vệ config trước thay đổi cùng PR.
- **Fingerprint chỉ phủ Git-visible worktree.** Bỏ qua file ignored, nội dung bên trong submodule/gitlink, metadata file (chỉ hash nội dung), và thư mục output. Thay đổi tạm thời rồi khôi phục y hệt trước khi kết thúc check sẽ không bị phát hiện vì so sánh là trước/sau ròng.
- **Log có thể chứa secret.** Receipt chỉ cắt độ dài, chưa tự che bí mật; xem lại trước khi gửi khách.
- **Mọi check tuần tự và bắt buộc.** Chưa có check tùy chọn, chạy song song, retry hay phụ thuộc giữa các check. Tool không tự cài dependency.
- **Hành vi `verify` trung thành với receipt.** Nếu receipt bị sửa để loại trừ sai đường dẫn, kết quả FRESH không còn đáng tin; `verify` không tự phát hiện receipt gian lận.
- **Nền tảng đã chạy thật:** Windows + .NET 11. Code dùng API cross-platform và có nhánh lệnh cho Unix trong test timeout, nhưng chưa có bằng chứng chạy trên Linux/macOS.
- Chưa có hook agent, web UI, GitHub Action, upload/cloud, LLM hay tự sửa code. Đó là cố ý trong MVP một ca.

## Việc tiếp theo sau MVP

1. Thử với một repo thật của bản thân có nhiều file hơn và một check .NET thật.
2. Thu thập phản hồi từ freelancer/agency trong đợt dùng thử đã được duyệt, ghi lại câu trả lời thật cho H1/H2/H3 thay vì suy diễn từ số sao hay lượt tải.
3. Chỉ thêm tính năng nếu có người dùng thật yêu cầu; nếu không, giữ làm portfolio và chuyển sang cơ hội kế tiếp.

## Giấy phép

MIT — xem [LICENSE](LICENSE). © 2026 dragonccm.
