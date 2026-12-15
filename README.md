# iPad Drawboard (Windows Ink 繪圖板)

讓 **iPad + Apple Pencil** 透過區域網路（Wi-Fi）直接變成 **Windows 10/11 原生 Windows Ink 繪圖板**。

- **iPad 端免安裝 App、免 Xcode 簽名**：透過 Safari 掃碼開啟（支援「加入主畫面」全螢幕 PWA）。
- **Windows 端免裝核心驅動**：使用 Windows 10 (1809+) / Windows 11 內建的 `CreateSyntheticPointerDevice` / `InjectSyntheticPointerInput` API 注入原生手寫筆事件。
- **支援完整筆跡資訊**：座標、壓感（`0~1024` + 自訂 Gamma 曲線）、X/Y 傾角（`-90°~+90°`）、Apple Pencil 懸停游標（支援懸停之 iPad 機型）、橡皮擦 Pen Flag、右鍵筆鍵。
- **螢幕畫面即時鏡像（類 Cintiq / Astropad 模式）**：
  - 使用 **DXGI Desktop Duplication (Direct3D 11)** 高效能擷取目標螢幕（並自動支援 GDI `BitBlt` 備援以相容雙顯卡筆電與多螢幕合併）。
  - 採用 **32×32 區塊差異偵測（Dirty-Rect 局部更新）**＋獨立 `/ws/video` 串流通道＋滑動視窗 ACK 背壓控制，畫筆局部筆觸只需傳輸數 KB 即可 60 FPS 更新，且完全不影響 Apple Pencil 筆跡延遲。
  - 支援在 Windows 端即時調整解析度上限（`1280px` / `1600px` / `1920px` / 原生）、目標幀率（`30 / 60 FPS`）、畫質與游標顯示。
- **內建一鍵自動更新**：啟動時自動檢查 GitHub Releases 最新版本（也可隨時點視窗右上「檢查更新」），下載後自動校驗 SHA-256 並原地覆蓋重啟，免重新下載也免重設防火牆。
- **繪圖體驗強化**：防手掌誤觸（僅接收 Apple Pencil）、多螢幕與長寬比鎖定（避免畫圓變橢圓）、可左右切換的側邊快捷鍵列（含按住型 `Space`/`Alt`/`Shift`/`Ctrl`）、雙指復原 / 三指重做手勢。

---

## 系統需求

- **Windows 端**：
  - Windows 10（版本 1809 以上）或 Windows 11
  - [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（僅建置時需要；發佈為獨立執行檔後免裝）
- **iPad 端**：
  - iPadOS Safari + Apple Pencil
  - 與 Windows 電腦在**同一個 Wi-Fi 區域網路**

---

## 快速開始（直接下載執行檔）

1. 前往 [Releases](https://github.com/dexterliu1214/ipad-as-drawboard/releases/latest) 下載單一獨立執行檔 **`iPadDrawboard-win-x64.exe`**（已內嵌網頁前端與 .NET Runtime，免安裝、免解壓縮）。
2. 在 Windows 上直接雙擊執行，並允許防火牆存取。
3. 用 iPad 相機掃描視窗上的 QR Code 以 Safari 開啟即可作畫。

- **GitHub Pages 入口與離線試畫測試頁**：<https://dexterliu1214.github.io/ipad-as-drawboard/>（可測試 Apple Pencil 壓感/傾角、下載 `.exe` 或輸入區網 IP 跳轉到 Windows 本機繪圖頁）。

---

## 從原始碼自行建置

### 1. 直接啟動開發版

在專案根目錄開啟 PowerShell / 終端機：

```powershell
dotnet run --project src\iPadDrawboard.Host
```

（若想指定不同 Port，例如 `9000`：`dotnet run --project src\iPadDrawboard.Host -- --port 9000`）

### 2. 打包成單一獨立 `.exe`（免安裝 .NET Runtime）

```powershell
dotnet publish src\iPadDrawboard.Host -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

完成後直接執行 `publish\iPadDrawboard.Host.exe`（網頁資源已內嵌進單一 `.exe` 中，不需附帶其他資料夾）。

---

## 連線與使用步驟

1. 在 Windows 執行 `iPadDrawboard.Host`。
2. 若 Windows 跳出**防火牆安全性警告**，請勾選「**私人網路**」並點選「**允許存取**」。
   - 若手動放行，可在系統管理員 PowerShell 執行：
     ```powershell
     New-NetFirewallRule -DisplayName "iPad Drawboard Host" -Direction Inbound -Protocol TCP -LocalPort 8765 -Action Allow
     ```
3. 在視窗左側確認選擇正確的區網 IPv4（例如 `192.168.x.x`），用 **iPad 相機掃描 QR Code** 並以 Safari 開啟。
4. **強烈建議全螢幕模式**：在 iPad Safari 點擊右上角「**分享 → 加入主畫面**」，再從桌面圖示開啟即可隱藏網址列與分頁列。
5. 打開任意支援 Windows Ink 的繪圖軟體即可作畫！

---

## 常見繪圖軟體壓感設定確認

- **Clip Studio Paint**：`檔案 → 環境設定 → 數位板 → 使用的數位板服務` 選擇 **Tablet PC**（Windows Ink）。
- **Krita**：`設定 → 設定 Krita → 數位板設定 → 數位板輸入 API` 選擇 **Windows 8+ Pointer Input (Windows Ink)**。
- **Photoshop**：預設即使用 Windows Ink（請確認未透過 `PSUserConfig.txt` 強制停用 `UseSystemStylus`）。
- **Blender / OneNote / Windows 白板**：開箱即用，原生支援 Windows Ink 壓感。

> **注意**：若繪圖軟體本身是以「系統管理員身分」執行，請也以「系統管理員身分」執行 `iPadDrawboard.Host`，否則 Windows UIPI 安全機制會阻擋跨權限的筆跡注入。

---

## 專案結構與二進位協定

```text
src/iPadDrawboard.Host/
├── Models/
│   ├── PenPacket.cs           # 20-byte 二進位筆跡封包 / 批次 coalesced 封包解析
│   └── TabletConfig.cs        # 螢幕映射、長寬比鎖定、壓感曲線設定
├── Native/
│   ├── Win32Pointer.cs        # Win32 POINTER_TYPE_INFO / POINTER_PEN_INFO P/Invoke
│   ├── Win32Keyboard.cs       # Win32 SendInput 鍵盤快捷鍵注入（含斷線自動釋放）
│   └── SyntheticPenInjector.cs# Windows Ink 虛擬筆狀態機與座標/壓感轉換
├── Server/
│   ├── TabletWebServer.cs     # Kestrel 靜態檔伺服器 + 低延遲 WebSocket
│   └── NetworkHelper.cs       # 實體區網 IPv4 自動排序（過濾 WSL/虛擬網卡）
├── UI/
│   └── MainForm.cs            # WinForms 控制面板 + QR Code + 系統匣
└── wwwroot/
    ├── index.html             # iPad PWA 繪圖板頁面
    ├── styles.css             # 深色防誤觸介面與可切換側邊快捷鍵列
    ├── app.js                 # Pointer Events (coalesced) + Binary WebSocket + 手勢
    └── manifest.json          # PWA 全螢幕設定
```

### 二進位 WebSocket 封包格式（Little-Endian）

- **單點封包 (`0x01`, 20 bytes)**：
  - `byte[0]`: `0x01`
  - `byte[1]`: `eventType` (`0=Leave, 1=Hover, 2=Down, 3=Move, 4=Up`)
  - `byte[2]`: `flags` (`bit 0 = Eraser`, `bit 1 = Barrel`)
  - `byte[3]`: `reserved` (`0`)
  - `byte[4..7]`: `float32 x` (`0.0 ~ 1.0`)
  - `byte[8..11]`: `float32 y` (`0.0 ~ 1.0`)
  - `byte[12..15]`: `float32 pressure` (`0.0 ~ 1.0`)
  - `byte[16..17]`: `int16 tiltX` (`-90 ~ 90`)
  - `byte[18..19]`: `int16 tiltY` (`-90 ~ 90`)
- **批次封包 (`0x02`, `2 + N × 19 bytes`)**：將瀏覽器 `getCoalescedEvents()` 打包一次送出以降低延遲。
- **延遲偵測 (`0x10` Ping / `0x11` Pong, 9 bytes)**：回傳 client timestamp 計算即時 RTT。
