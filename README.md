# SMD 动画拼接工具（Crowbar 风格 UI · 内嵌 Source 2 工具链）

Windows 图形界面工具，采用 [ZeqMacaw/Crowbar](https://github.com/ZeqMacaw/Crowbar) 的 WinForms 界面风格，提供 SMD 拼接、手臂合并、GLB 动作转 SMD、GLB 自带贴图转 VTF/VMT、VPK / SourceBox VPKMOD / Source 2 资源查看与 3D 预览。

## 下载

- [下载最新版 smd_merge.exe](https://github.com/MinGUWU0139/smd-merge/releases/latest/download/smd_merge.exe)

发布版是单个 EXE（约 162 MB）。`Source2Viewer`（3D 渲染器）、`VRF`（ValveResourceFormat 反编译后端）、`smd_vpk`（VPK / SourceBox VPKMOD 读取器）、GLB 转 SMD 与 GLB 贴图转 VTF/VMT 转换器都已内嵌在 EXE 里，不需要另外安装。

> 发布版 EXE 超过 GitHub 普通仓库单文件 100 MB 的限制，所以放在 Releases 附件中。仓库里保留完整源码与编译时嵌入的资源。
>
> 两个较大的内嵌运行时在仓库里以 4 MiB 分卷保存（`*.gz.part001` 等），编译前先运行 `tools\reassemble_resources.ps1` 还原并校验 SHA-256。

## 功能

### SMD 拼接

- 三文件拼接：主骨骼（决定骨骼表）+ 机件动画 + 身体动画
- 身体动画里存在的骨骼逐帧取身体动画
- `slide / clip / hammer / silencer / trigger` 逐帧取机件动画
- 其余骨骼保留主骨骼的静止值
- 位置缩放倍数（旋转不变）
- 输出为 6 位小数的 SMD

### 手臂合并

- 把手套 / 袖子模型的网格和骨骼挂到目标模型
- 可选择逐骨骼世界矩阵重定向，让网格对齐目标骨架的当前姿势
- 顶点权重里的骨骼下标同步重映射

### GLB 转 SMD

- 将 Source 2 Viewer 导出的 viewmodel / weapon 双 skin GLB 动作转换回 Source 1 SMD（GLB 需包含两个 skin 与动画通道）
- 每个 GLB 生成 `viewmodel` 动画、`weapon` 机件动画和静止姿势合并模型三份 SMD
- 可设置采样帧率（FPS，默认 30），按该帧率对 GLB 的平移 / 旋转 / 缩放轨道采样并输出 6 位小数；采样包含动作时长的最后一帧
- 支持文件多选、输入 `|` 分隔的多个路径、“添加文件夹”递归扫描子目录，以及直接拖入 GLB 文件或文件夹
- 批量模式为每个 GLB 建立单独输出子目录；最终动作可统一输出到 `action` 文件夹，同名文件自动追加 `_2`、`_3` 等后缀
- 无效或找不到的输入会跳过并提示；单个文件失败不中断其余任务，结束后汇总成功与失败数量
- 可勾选“自动代入 SMD 拼接并输出动作”：把本次 GLB 转出的静止合并模型作为主骨骼、weapon 机件动画作为机件、viewmodel 动画作为身体，自动执行三文件拼接；拼接位置放大倍数可调，最终动作输出到 `action\<文件名>_reload.smd`

### VPK 查看器

- 支持 VPK v1 / v2（含多分块文件与签名状态显示）
- 文件夹树 + 当前目录文件列表，显示名称、解压后大小、数量、类型、扩展名、Archive
- 搜索、后退 / 前进 / 上级
- 提取选中、全部提取、CRC 校验
- 内置预览（文本 / 图片 / 可识别资源，其余显示十六进制）
- 另存为、调用系统关联程序打开
- 使用内嵌的 ValveResourceFormat 后端预览或反编译 Source 2 资源
- `vmdl_c` 等模型可通过内嵌的 Source 2 Viewer 3D 渲染窗口查看（旋转 / 平移 / 缩放）
- `vnmclip_c` / `vnmskel_c` 动画与骨架资源可直接反编译为 glTF/GLB（保留动画轨道），不再按普通资源输出文本/DMX
- 导出 `.vnmclip_c` 动作时可勾选“同时导出动作音频”：解析动作内的 `CNmClipDocEvent_Sound` 事件，随 GLB 一起导出 WAV、`audio_events.json` 事件清单和可直接粘贴到 Source 1 模型 QC 的 `*_events.qc` 片段（含帧号与 `AE_CL_PLAYSOUND` 事件）
- 支持直接打开或拖入 SourceBox `.vpkmod` 模组包：自动解析并缓存内嵌 VPK，显示模组名称、作者/说明及内部文件；目录浏览、搜索、提取、校验、预览与反编译照常使用

### GLB 贴图转 VTF/VMT

- 读取 GLB 自带的 PNG/JPEG 贴图、法线贴图和 ORM 材质信息，生成 Source 1 可用的 VTF 与 VMT
- 高质量 DXT5（BC3）压缩，保留完整 mipmap 链；支持普通贴图、法线贴图、ORM 参数贴图与去重材质
- 法线贴图按 Source 1 约定翻 Y；自动生成低反射的武器风格 VMT，可由 ORM 的金属度/粗糙度派生 ENVMASK 与环境反射
- 可填写 QC 材质路径，用于写入 VMT 的贴图引用；留空则只写文件名

### 低完整性环境兼容

如果工具以低完整性令牌运行（例如受限的自动化环境）：

- 所选输出目录不可写时，自动改存到 `%USERPROFILE%\AppData\LocalLow\SMDTools\VrfOutput\<时间戳>_<文件名>`
- VRF 暂存目录使用 `LocalLow\SMDTools\VrfPreview`
- 3D 预览和解包临时文件也写入 `LocalLow\SMDTools`

普通权限运行时，反编译仍优先写入用户选择的目录。

### AI 指令接口

支持 `--ai` 命令行协议，便于其他程序或 AI 进行结构化调用，详见 [docs/AI指令集.md](docs/AI指令集.md)。可用 `smd_merge.exe --ai --schema` 获取操作清单。

## 仓库结构

```text
Crowbar.vbproj          VB.NET WinForms 工程
Core/                   Crowbar 核心逻辑与启动入口（含 --ai 嵌入资源解析）
Widgets/                Crowbar 页面与 SMD / VPK 用户控件
My Project/             程序集信息与资源
Resources/              图标、Crowbar 依赖及内嵌运行所需资源
  smd_core.dll            AI 指令接口
  glb2smd.dll             GLB 动作转 SMD 转换器（内嵌资源）
  glb2vtf.dll             GLB 贴图转 VTF/VMT 转换器（内嵌资源）
  smd_vpk.exe             VPK 读取辅助程序
  smd_vrf.exe.gz          ValveResourceFormat 反编译后端（gzip）
  smd_viewer3d.exe.gz     Source 2 3D 渲染器（gzip）
  *.gz.part001 ...        上述两个运行时的仓库分卷（编译前还原为 .gz）
tools/
  reassemble_resources.ps1  合并分卷并校验两个内嵌运行时
  smd_vpk/                smd_vpk 的 C# 源码
  smd_core/               AI 指令接口源码
  glb_to_smd/             GLB 转 SMD 源码（GlbToSmd.cs）
  glb_to_vtf/             GLB 贴图转 VTF/VMT 与 DXT5 编码器源码
  smd_viewer3d/           自定义 3D 视口窗体及其入口文件
  low_integrity/          低完整性令牌启动工具源码（测试用）
  third_party/            ValveResourceFormat 许可与声明
docs/AI指令集.md          --ai 协议说明
LICENSE                  Crowbar 上游许可（CC BY-SA 3.0）
```

`Resources/Source2Viewer.exe.gz` 是开发过程中遗留、当前构建未嵌入的官方 GUI 资源，不包含在本仓库里。

## 编译

需要 Windows 自带的 .NET Framework 4.x 和 MSBuild（不需要安装 Visual Studio）：

```bat
rem 首次编译前，把 Resources 下的分卷还原为 .gz 并校验 SHA-256
powershell -NoProfile -ExecutionPolicy Bypass -File tools\reassemble_resources.ps1
C:\Windows\Microsoft.NET\Framework\v4.0.30319\MSBuild.exe Crowbar.vbproj /t:Build /p:Configuration=Release /p:Platform=x86
```

输出：`bin\x86\Release\smd_merge.exe`。

也可以直接使用旧版 .NET Framework 编译器分别查看 `tools` 中的辅助源码。`Resources` 中还原出的两个 `.gz` 文件是构建时作为 EmbeddedResource 嵌入的预编译运行时，请保持原样；分卷文件在上游更新时需要同步重新生成。

## 许可与声明

- 本项目是 Crowbar 的修改版（UI、SMD 工具、VPK 与 Source 2 功能均已修改或新增），并非 Crowbar 官方版本；上游作者为 ZeqMacaw，见 [LICENSE](LICENSE)。
- Source 2 资源解析/渲染基于 [ValveResourceFormat](https://github.com/ValveResourceFormat/ValveResourceFormat)，许可与第三方声明见 [tools/third_party/ValveResourceFormat](tools/third_party/ValveResourceFormat)。

## 更新记录

### v2.5.0（2026-12-31）

- 新增“GLB贴图转VTF/VMT”页签：从带贴图的 GLB 生成 DXT5 VTF、完整 mipmap 和自动生成的 VMT
- 支持 ORM 金属度/粗糙度转 ENVMASK，并提供低反射武器风格 VMT；可写入 QC 材质路径
- VPK 查看器支持 SourceBox `.vpkmod`：自动解包缓存内嵌 VPK并展示模组信息
- 完善 VPK/Source 2 资源预览、动作音频与批量处理体验

### v2.4.0（2026-12-25）

- “GLB 转 SMD”页签更名为“cs2glb动作转smd动作”，新增 GLB 文件/文件夹拖入支持
- 新增“自动代入 SMD 拼接并输出动作”选项：自动将转换得到的静止模型、机件动画、身体动画代入拼接，并支持拼接位置放大
- 批量转换时各 GLB 的中间结果仍独立保存，最终动作统一输出到 `action` 文件夹，重名自动编号
- GLB 采样帧率默认值由 24 调整为 30，并修复末尾帧被少算一帧的问题
- 恢复旧版 smd_merge 图标

### v2.3.4（2026-12-20）

- 新增“GLB 转 SMD”页签：将导出的 GLB 动作转回 viewmodel、weapon 动画 SMD 与静止合并模型
- 支持设置采样 FPS，并以逐帧 TRS 重建骨骼动画；修复合并静止 SMD 缺少 `end` 导致 Blender 导入报错的问题
- 支持批量转换：多选文件、添加文件夹（可选包含子文件夹）、按 `|` 分隔输入、每文件独立输出子目录与重名自动编号
- 批量任务逐文件报告进度，无效项跳过、失败不中断，完成后汇总结果

### v2.3.3（2026-12-20）

- 勾选“同时导出动作音频”后，额外在 `*_audio` 目录生成 `<动作名>_events.qc`
- QC 片段按动作导出的 GLB 帧率写入 `fps`，并把每个声音事件写到开始帧（帧号从 0 起）
- 事件使用 `AE_CL_PLAYSOUND`（Source 1 数值事件 ID 为 `5004`），片段中的 SMD 路径按需替换

### v2.3.2（2026-12-20）

- VPK 查看器新增“同时导出动作音频”复选框（仅选中 `.vnmclip_c` 动作时可用，默认关闭）
- 解析动作的声音事件轨道，读取事件开始帧、持续时间、relevance 与声音事件名
- 按事件定义解析 `vsndevts_c`（含 `base` 继承），提取对应 VSND 音频
- 导出 GLB 时同步生成 `*_audio/*.wav` 与 `audio_events.json`，清单记录每个事件的帧位置、源音频与导出文件

### v2.3.1（2026-12-20）

- 修复动画反编译没有输出 GLB 的问题：`vnmclip_c` / `vnmskel_c` 现在使用 glTF/GLB 导出模式
- 模型、动作、骨架均调用内嵌 VRF 的 glTF 导出器；动作文件输出 `.glb`

### v2.3.0（2026-12-20）

- 重做到 Crowbar 风格的 WinForms 界面并恢复 SMD 拼接 / 手臂合并
- 内嵌 ValveResourceFormat 后端与 Source 2 Viewer 3D 渲染器
- VPK 查看器支持目录浏览、搜索、提取、校验、内置预览、另存为、系统打开、反编译和 3D 查看
- 修复低完整性环境下 3D 预览、VPK 临时文件与 VRF 反编译目录访问被拒绝的问题，统一使用 `LocalLow\SMDTools`
- 保留 `--ai` 指令接口
