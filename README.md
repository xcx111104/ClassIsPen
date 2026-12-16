# ClassIsPen

一套独立的 Windows 桌面批注 / 白板工具条（WPF，.NET 10，单文件发布）。
界面与交互参照「畅言智慧课堂」里的那套组件，由本项目自己重写实现：代码独立编写，不含其程序、素材或代码片段，也不用安装 / 登录畅言。

## 目录结构

```
PenBar2/          源码（C# / WPF，.NET 10，单文件发布）
  *.cs            全部源码（主工具条、批注层、聚焦、计时器、天气、彩边光效等）
  Assets/         嵌入的资源（工具条底图、提示音 wav）
  PenBar2.csproj  工程文件（AssemblyName = ClassIsPen）
release/
  ClassIsPen.exe  直接可运行的单文件程序（win-x64，自包含）
  说明.txt         详细使用说明（功能、操作、注意事项）
```

## 主要功能

- **批注工具条**：贴在屏幕底部的悬浮工具条，画笔 / 板擦 / 圈画板擦 / 手掌擦 / 调色 / 清屏 / 撤销等
- **手掌擦**：按手掌接触面积判定，大小由落掌那一刻决定，单指与手掌混拖都能擦，松手自动回到画笔
- **聚焦**：定格抓屏 + 框选，聚焦前的笔迹压暗并锁定（不可擦、不可撤销），保存可选「仅图片 / 图片+板书」
- **计时器**：倒计时（最后 10 秒每秒短叮、归零三连音、结束 3 秒自动收起且不关主界面）、秒表（计次）、时钟（全屏翻牌钟）
- **时钟**：向上翻页的翻牌钟 + 年/月/日 星期 + 农历 + 自动定位天气（当前天气与逐小时预报）；支持中国国家授时中心自动对时与手动校准
- **天气**：默认按网络自动定位（城市·区），小米天气接口取当前天气与逐小时预报，每小时自动更新
- **其他**：关于页诊断信息、运行库切换、边缘彩光、托盘菜单、隐藏/恢复工具条、白板模式等

详细操作与说明见 [`release/说明.txt`](release/说明.txt)。

## 运行

- 直接运行 `release/ClassIsPen.exe`（Windows 10/11 x64，自包含 .NET 运行时，无需安装）。
- 默认需要本机有 ClassIsland 在运行（也可在关于页/菜单里切换为「使用系统 .NET」以绕过ClassIsland检查，避免无法正常使用，后续可能会加入ClassIsland，谁知道呢，绕过需点击右上角蓝色版本号7下后打开开关，开关不会自动关闭）。

## 从源码构建

需要 .NET 10 SDK（Windows）：

```powershell
cd PenBar2
dotnet publish PenBar2.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true -o ..\out
```

产物为 `out\ClassIsPen.exe`。

## 说明

- 天气数据来自小米天气接口，城市定位使用 ipinfo / ip-api，以及小米定位接口；均为免 Key 的公开接口，若后续接口变化只需调整 `PenBar2/WeatherService.cs`。
- 本程序不写日志文件，设置项保存在 `HKCU\Software\ClassIsPen`。
