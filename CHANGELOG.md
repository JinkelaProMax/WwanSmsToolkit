# 更新日志 / Changelog

## v1.0.6 (2027-01-03)

### 中文
- **紧急修复长期使用产生的内存泄漏相关 bug。**

### English
- **Emergency fix for memory leak bugs occurring during long-term use.**

---

## v1.0.5 (2026-12-29)

### 中文
1. **优化验证码自动识别机制**：扩充常见验证码关键词并支持「数字在前 / 关键词在后」与「关键词在前 / 数字在后」双向提取，兼容更多运营商及平台短信格式。
2. **优化 SINR 波形识别**：过滤高通 NR5G 基带短周期 DRX 省电瞬间上报的 `-20 dB (0xFF38)` 占位值，消除信号波形异常下探。
3. **继续优化锁屏 / 休眠唤醒逻辑**：唤醒后先轻量探测现有 QMI 会话活性，避免误拆存活连接触发 `0x8007139F` 冲突，并自动同步刷新 5G CPE 控制台状态。

### English
1. **Improved OTP / Verification Code Detection**: Expanded keyword matching and added bidirectional extraction (both keyword-before-code and code-before-keyword) for broader carrier and service SMS formats.
2. **Improved SINR Waveform Filtering**: Filtered out Qualcomm NR5G DRX idle sentinel readings (`-20 dB / 0xFF38`) to prevent artificial downward spikes on the live signal chart.
3. **Further Improved Lock Screen / Sleep Wakeup Recovery**: Probes existing QMI session liveness before reconnecting on resume/unlock to avoid `0x8007139F` session state conflicts, and automatically refreshes the 5G CPE Console.

---

## v1.0.4 (2026-12-28)

### 中文
1. **新增 SIM 卡更换弹窗检测**：检测到 SIM 卡热插拔更换时自动弹窗提示并支持一键重启软件，确保各项功能与基带状态干净切换。
2. **修复 5G CPE 控制台刷新功能**：点击右上角「立即刷新」及状态页「刷新状态」时强制重新枚举 MBN 接口，同步更新运营商、SIM 与固件信息。
3. **修复其他已知轻量 bug**：修正 SIM 运营商网络锁检测（QMI UIM）解析偏移与状态判定逻辑等细节问题。

### English
1. **Added SIM Card Swap Detection Prompt**: Automatically detects SIM card hot-swap events and prompts to restart the app cleanly so all WWAN and 5G CPE features stay in sync.
2. **Fixed 5G CPE Console Refresh**: Clicking "Refresh Now" in the 5G CPE Console (or "Refresh Status" in Status view) now forces a fresh MBN interface query to update carrier, SIM, and firmware info.
3. **Minor Bug Fixes**: Fixed QMI UIM carrier network lock detection parsing and status evaluation along with other minor issues.
