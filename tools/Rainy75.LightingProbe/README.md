# Rainy75 灯效协议测试工具

在 Rainy75 项目根目录运行。工具仅选择修订 0111 的有线 5055、FF1C:0092 接口。先在当前驱动停止实时灯光。程序会在每次写灯前另存当下的设备快照；正常结束或 Ctrl+C 后，恢复本轮改过的灯光并读取设备复核。若设备中途拔离，进程无法确认恢复，保留的 before.json 可用于核对。

~~~powershell
& ./.tools/dotnet/dotnet.exe build tools/Rainy75.LightingProbe/LightingProbe.csproj -c Release
$probe = 'tools/Rainy75.LightingProbe/bin/Release/net10.0-windows/LightingProbe.dll'
& ./.tools/dotnet/dotnet.exe $probe snapshot
& ./.tools/dotnet/dotnet.exe $probe steady
~~~

`steady` 每档持续发帧，当前状态一直维持到观察者确认。阶段顺序为 A 完整帧、B 仅顶排、C 顶排加板载呼吸、D 顶排加自定义板载配色、E 完整帧双色区动态对照。`observe` 包含停发观察，适合区分单次报文与连续报文的表现。`wave`、`contrast`、`live`、`mask` 为定时实验，`calibrate` 验证单灯读回及恢复，`matrix` 核对 20 个板载模式。

手动推进时，在第二个 PowerShell 窗口中，将本轮日志中的 dir 和最新 observe 事件的 stage 代入以下命令。等新的 observe 事件出现，再观察下一段。也可在同一目录创建名为 stop 的文件，结束交互测试并执行恢复。

~~~powershell
New-Item -ItemType File -Path (Join-Path $dir ($stage + '.next'))
~~~

原始记录在项目的 `.tools/lighting-lab` 中。程序记录主机完成写入的频率，实灯结果需观察者另行记录。每组实验都可单独复跑。

`product` 通过成品窗口的启动动作和实时输出线程测试，窗口保持隐藏。先检查主屏取色启停，然后保持 `music-wave`（系统音频加波纹）直到创建 `music-wave.next`。之后在一次音频会话内依次切换常亮、呼吸、逐键静态、全灭、滚动。停止后检查板载滚动模式读回，再恢复测试前的灯光并比对设备快照。

`verify` 运行同一回归流程，短时发帧并自动结束，适合发布前重跑。持续光效的目视观察使用 `product`。
