# DreamNotes

Windows 桌面版 iCloud 備忘錄工具（WPF + WebView2），由 [https://teddream.tw/](https://teddream.tw/) 發想，反重力（Antigravity）開發。

## 主要功能
- **精簡無干擾介面**：自動隱藏 iCloud 網頁頂部導覽列，保留完整 Apple 備忘錄體驗（支援圖片、表格、待辦清單、釘選、搜尋與即時雙向同步）。
- **右鍵複製 / 貼上支援**：針對 iCloud `notes3` 畫布編輯器客製化右鍵選單（複製、剪下、貼上、全選）與快捷鍵完整支援。
- **持久登入與可選自動登入**：使用 Windows DPAPI 加密保存登入 Cookie，並具備每 15 分鐘靜默 Keep-Alive；亦可選配本機 DPAPI 加密的 **iCloud 自動登入**，隔夜 Session 過期時自動完成兩階段登入並勾選保持登入。
- **系統匣常駐 & 全域快捷鍵**：關閉視窗自動縮小至系統匣，按 `Ctrl + Alt + N` 隨時喚出或收合，支援釘選最上層與記憶視窗位置。
- **應用程式啟動密碼鎖**：可設定本機啟動密碼（Salted SHA-256），支援縮小至背景自動上鎖。
- **智慧圖片轉文字（OCR）**：
  - 預設使用 **Windows 10/11 內建離線 OCR**（電腦印刷體與截圖零消耗 Token）。
  - 支援直接擷取備忘錄內圖片、剪貼簿截圖（`Win + Shift + S` → `Ctrl + V`）或拖曳圖片檔。
  - 可選填 **Gemini API Key**（DPAPI 加密儲存在本機），遇手寫筆記自動無感切換或一鍵轉手寫辨識；留空則完全停用雲端 AI。

## 系統需求
- Windows 10（1809 / Build 17763 以上）或 Windows 11（64 位元）
- Microsoft Edge WebView2 Runtime（Windows 11 與新版 Windows 10 均已內建）

## 授權條款
本專案採用 [MIT License](LICENSE)。
