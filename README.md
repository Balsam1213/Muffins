# Muffins

Windows 11 24H2+ x64 的 Spotify 任务栏播放条。解压完整发布包后运行 Muffins.exe。在本机 Spotify 播放一首歌即可连接。再次运行 Muffins 会展开已有实例。

- 点击封面或歌名展开面板。Esc 或点击面板外部收起。进度条在 Spotify 提供定位权限和有效范围时可拖动。
- 选择「弹出浮窗」，拖动顶部空白或 Muffins 字样移动，靠近屏幕边缘时吸附。图钉开关置顶，「回任务栏」恢复停靠。
- 任务栏空间不足、自动隐藏、全屏或无法识别边界时，使用托盘图标打开面板。右键可设置或退出。
- 设置中可以切换任务栏歌词、字号、透明度、取色、联网和登录启动。启用登录启动后若移动程序，请在新位置重新开关该选项。
- 支持导入当前歌曲的 UTF-8 LRC，优先于缓存。歌词下的加减按钮按每次 0.2 秒调整该曲，同步提前用加号。
- 默认向 LRCLIB 查询歌名、歌手、专辑和可用时长。联网可关闭。设置、启动耗时记录及歌词存放于 %LOCALAPPDATA%\Muffins。

## 构建和验证

使用 .NET 10 SDK，在项目根目录执行以下 PowerShell 命令。

```powershell
dotnet publish -c Release -o dist/Muffins
Start-Process .\dist\Muffins\Muffins.exe -ArgumentList --test -Wait
Get-Content "$env:TEMP\Muffins-check.txt"
Compress-Archive -Path dist/Muffins -DestinationPath dist/Muffins-win-x64.zip -Force
```

测试涵盖布局、歌词解析和模拟服务响应，并打开面板读取当前 Spotify 会话。开启联网时可能查询当前曲目。播放器使用 Windows GSMTC，会话可用能力随客户端而变。任务栏通过 UI Automation 读取空位，系统更新可能影响边界识别。
