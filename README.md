# Muffins

Muffins 是面向 Windows 11 24H2+ x64 的轻量 Spotify 任务栏播放器。它通过 Windows 媒体会话连接本机 Spotify，沿用客户端已有的登录状态。桌面界面使用 C#、WPF 和 .NET 10。

## 使用

[下载 Muffins v0.1.0](https://github.com/Balsam1213/Muffins/releases/tag/v0.1.0)

Windows x64 安装版使用 `Muffins-*-win-x64-Setup.exe`，默认安装到当前用户的 `%LOCALAPPDATA%\Programs\Muffins`，无需管理员权限。安装后从开始菜单启动。卸载保留本地设置、歌词和缓存。

当前安装包未做代码签名，Windows 可能显示未知发布者或 SmartScreen 提示。Release 页面提供两个下载附件的 SHA-256 校验值。

便携版解压完整 ZIP 后运行 `Muffins.exe`。两种版本都包含 .NET 运行时。在本机 Spotify 播放一首歌即可连接。Muffins 使用单实例机制。切换版本或覆盖升级前，请先从托盘退出正在运行的 Muffins。

- 未启动 Spotify 或尚无可用曲目时，仅保留 Muffins 托盘图标。点击可启动 Spotify、打开设置或退出。暂停保留播放条。
- 任务栏只显示封面和当前歌词，暂无同步歌词时显示歌名。点击展开面板即可播放、暂停和切歌。Esc、向下箭头或点击外部收起。电源图标可完全退出。
- 拖动进度条实时预览歌词，松手定位，Esc 取消。也可点击歌词跳转。没有定位权限时进度只读，无时间轴时可手动滚动歌词。
- 选择「弹出浮窗」，拖动顶部或双行歌词移动，靠近屏幕边缘自动吸附。置顶时切换至其他应用会变为双行歌词，悬停约 300 毫秒展开，双击也可展开。「回任务栏」恢复停靠。
- 任务栏空间不足、自动隐藏、全屏或无法识别边界时，用托盘图标打开面板。右键可设置或退出。
- 设置提供背景不透明度、歌词字号、封面取色、减少动态效果、联网和登录启动。关闭 Windows 透明效果或使用高对比度时改用实色。首次升级会把原版默认 96% 不透明度改为 63%，其他数值保留。
- 支持导入当前歌曲的 UTF-8 LRC，优先于缓存。歌词下的加减按钮按每次 0.2 秒调整该曲，同步提前用加号。
- 默认向 LRCLIB 查询歌名、歌手、专辑和可用时长。未获取到歌词时，点击歌词区域中央的刷新图标即可重试。设置中的「重新查询」也可刷新在线缓存。手动导入的 LRC 优先，关闭联网后只从本地读取。

## 开发与日志

- [AGENTS.md](AGENTS.md) 记录代码入口、关键行为和验证约定。
- [CHANGELOG.md](CHANGELOG.md) 记录功能变更、测试结果和待验证项。
- 运行数据位于 `%LOCALAPPDATA%\Muffins`。其中 `status.log` 记录最近一次启动到托盘就绪的耗时，`settings.json` 保存偏好，歌词导入和缓存也保存在该目录。

## 构建和验证

使用 .NET 10 SDK，在项目根目录执行以下 PowerShell 命令。

```powershell
dotnet publish -c Release -o dist/MuffinsGlass
Start-Process .\dist\MuffinsGlass\Muffins.exe -ArgumentList --test -Wait
Get-Content "$env:TEMP\Muffins-check.txt"
Copy-Item README.md,CHANGELOG.md,AGENTS.md dist/MuffinsGlass
Compress-Archive -Path dist/MuffinsGlass -DestinationPath dist/MuffinsGlass-win-x64.zip -Force
```

要从同一份 Windows x64 构建生成安装版和便携版，使用 Inno Setup 7，并把编译器路径传给发布脚本。两个文件会写入 `dist/0.1.0`。脚本不覆盖已存在的同版本文件。

```powershell
.\Build-Release.ps1 -InnoCompiler "C:\Program Files\Inno Setup 7\ISCC.exe" -Version 0.1.0
```

测试涵盖布局、歌词解析和模拟服务响应，并打开面板读取当前 Spotify 会话。开启联网时可能查询当前曲目。播放器使用 Windows GSMTC，会话可用能力随客户端而变。任务栏通过 UI Automation 读取空位，系统更新可能影响边界识别。

附加参数 `--test --verify-position` 会向当前可定位的 Spotify 会话提交一次当前位置请求。普通 `--test` 不发送播放指令。

- `--test --check-glass` 在面板背后短暂显示红蓝色块和细条纹，采样测试窗口验证透色和模糊。请保持测试面板无遮挡。高对比度、关闭系统透明效果或背景不透明度设为 90% 以上时不做强度断言。
- `--test --verify-jump` 使用模拟鼠标事件和指定的轨道坐标，向本机 Spotify 发送真实跨位置跳转，再尝试恢复原进度。请在暂停状态下测试，避免听到跳转。切歌或播放状态发生变化时不再恢复。
- `--test --verify-previous` 需要本机 Spotify 暂停在一首可定位且有后续曲目的歌曲上。测试会短暂播放并切换曲目，结束后尽量恢复原曲、进度和暂停状态。
- `--test --verify-lyrics` 使用固定曲目直接验证 LRCLIB 的精确查询、专辑名不一致和艺名不同的补查。
- `--test --verify-current-lyrics` 使用临时空缓存查询本机 Spotify 当前歌曲，并将曲目信息和查询结果写入本地测试日志。

系统磨砂不可用时会回退到半透明背景。关闭 Windows 透明效果、启用高对比度或将背景不透明度设为 100% 时显示实色。

## 内存验证

运行 `Muffins.exe --profile` 自动测试任务栏、展开、浮窗、设置和返回任务栏，结果保存在 `%TEMP%\Muffins-profile.txt`。加 `--early` 可验证启动后立即展开。采样会显示窗口，建议先退出其他 Muffins 实例。

用 Release 版连接正在播放的 Spotify，分别记录启动、任务栏常驻、展开歌词、切歌和收起后的工作集。以下命令每秒采样一次，单位为 MiB。

```powershell
1..120 | ForEach-Object {
    Get-Process Muffins | Select-Object Id, CPU,
        @{Name='WorkingSet';Expression={[math]::Round($_.WorkingSet64 / 1MB, 1)}},
        @{Name='PrivateBytes';Expression={[math]::Round($_.PrivateMemorySize64 / 1MB, 1)}}
    Start-Sleep -Seconds 1
}
```

100 MiB 是常驻工作集目标。启动和首次收起面板后各检查一次，未拖动进度且工作集超过 85 MiB 时请求 Windows 回收驻留页。重新访问这些页面时，工作集会回升。比较不同版本时应同时查看私有提交量和持续使用后的工作集，避开刚回收后的瞬时低值。
