# Muffins

Muffins 是面向 Windows 11 24H2+ x64 的轻量 Spotify 任务栏播放器。它通过 Windows 媒体会话连接本机 Spotify，沿用客户端已有的登录状态。桌面界面使用 C#、WPF 和 .NET 10。

## 使用

解压完整发布包后运行 `Muffins.exe`。在本机 Spotify 播放一首歌即可连接。再次运行 Muffins 会展开已有实例。

- 点击封面或歌名展开面板。Esc 或点击面板外部收起。进度条在 Spotify 提供定位权限和有效范围时可拖动。
- 选择「弹出浮窗」，拖动顶部空白或 Muffins 字样移动，靠近屏幕边缘时吸附。图钉开关置顶，「回任务栏」恢复停靠。
- 任务栏空间不足、自动隐藏、全屏或无法识别边界时，使用托盘图标打开面板。右键可设置或退出。
- 设置中可以切换任务栏歌词、字号、透明度、取色、联网和登录启动。启用登录启动后若移动程序，请在新位置重新开关该选项。
- 支持导入当前歌曲的 UTF-8 LRC，优先于缓存。歌词下的加减按钮按每次 0.2 秒调整该曲，同步提前用加号。
- 默认向 LRCLIB 查询歌名、歌手、专辑和可用时长。联网可关闭。

## 开发与日志

- [AGENTS.md](AGENTS.md) 记录代码入口、关键行为和验证约定。
- [CHANGELOG.md](CHANGELOG.md) 记录功能变更、测试结果和待验证项。
- 运行数据位于 `%LOCALAPPDATA%\Muffins`。其中 `status.log` 记录最近一次启动到托盘就绪的耗时，`settings.json` 保存偏好，歌词导入和缓存也保存在该目录。

## 构建和验证

使用 .NET 10 SDK，在项目根目录执行以下 PowerShell 命令。

```powershell
dotnet publish -c Release -o dist/Muffins
Start-Process .\dist\Muffins\Muffins.exe -ArgumentList --test -Wait
Get-Content "$env:TEMP\Muffins-check.txt"
Compress-Archive -Path dist/Muffins -DestinationPath dist/Muffins-win-x64.zip -Force
```

测试涵盖布局、歌词解析和模拟服务响应，并打开面板读取当前 Spotify 会话。开启联网时可能查询当前曲目。播放器使用 Windows GSMTC，会话可用能力随客户端而变。任务栏通过 UI Automation 读取空位，系统更新可能影响边界识别。

## 内存验证

用 Release 版连接正在播放的 Spotify，分别记录启动、任务栏常驻、展开歌词、切歌和收起后的工作集。以下命令每秒采样一次，单位为 MiB。

```powershell
1..120 | ForEach-Object {
    Get-Process Muffins | Select-Object Id, CPU,
        @{Name='WorkingSet';Expression={[math]::Round($_.WorkingSet64 / 1MB, 1)}},
        @{Name='PrivateBytes';Expression={[math]::Round($_.PrivateMemorySize64 / 1MB, 1)}}
    Start-Sleep -Seconds 1
}
```

100 MiB 是常驻工作集目标。启动和首次收起面板后各检查一次，窗口空闲且工作集超过 85 MiB 时请求 Windows 回收驻留页。重新访问这些页面时，工作集会回升。比较不同版本时应同时查看私有提交量和持续使用后的工作集，避开刚回收后的瞬时低值。
