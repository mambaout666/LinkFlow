# 开发与测试

Windows x64，使用系统 .NET Framework 4.8 的 C# 编译器、WPF 和 .NET 类库。源代码和资源在 src 目录。构建脚本不下载依赖。请在项目根目录的 PowerShell 中运行下列命令。

```powershell
.\build.ps1
```

生成 app\LinkFlow.exe。程序旁边的 Data 文件夹保存用户状态，不要随程序分发。

## 本机回归测试

测试需要 Python 3 运行仅监听回环地址的标准库 HTTP 模拟站点。界面测试需要可用的 Windows 桌面会话。测试文件保存在 work 内。

```powershell
.\build.ps1 -TestCore
.\build.ps1 -Smoke
python.exe .\tests\server.py EngineTests Smoke
.\build.ps1 -TestUI
.\work\Preview.exe
```

EngineTests 分两次启动，检查跨进程续传、链接保护、断连重试、HTTP 200 带 Content-Range、中文文件名、单流、未知大小、空文件、错误分段、SHA-256 错误及同名保护。Smoke 经 WPF 按钮事件调用真实队列，确认单文件、筛选、暂停、恢复和批量下载。Preview 渲染样例窗口，不会运行真实下载。tests\Probe.cs 另提供自选公开 URL 的在线验证，单文件在 10 MiB 以下会下载并清理测试文件。
