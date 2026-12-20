# SMD 动画拼接工具 · AI 指令集（smd-ai/1）

本工具支持非交互的 **AI 指令接口**：把一个 UTF-8 JSON 请求交给 `smd_merge.exe --ai`，程序按顺序执行指令，返回机器可读的 JSON 响应。AI / 自动化脚本只需读写 JSON 文件，不需要截图、鼠标或键盘。

- 协议：`smd-ai`，版本 `1`
- 工具版本：`2.2.0`
- 指令：`describe` / `inspect` / `merge` / `retarget` / `attach`
- AI 模式不会打开图形界面
- 请求与响应均为 UTF-8；响应输出不带 BOM

## 1. 命令入口

```bat
smd_merge.exe --ai <请求.json> [响应.json]
smd_merge.exe --ai <请求.json> --stdout
smd_merge.exe --ai - --stdout
smd_merge.exe --ai --schema <schema.json>
smd_merge.exe --ai --schema -
smd_merge.exe --ai --help
```

| 写法 | 作用 |
| --- | --- |
| `--ai 请求.json` | 文件模式；响应写到 `<请求文件名去扩展名>.response.json`，与请求同目录 |
| `--ai 请求.json 响应.json` | 文件模式；响应写到指定路径 |
| `--ai 请求.json --stdout` | 从文件读请求，把响应 JSON 写到标准输出 |
| `--ai - --stdout` | 从标准输入读整个请求，把响应写到标准输出；**stdin 必须是 UTF-8 字节** |
| `--ai --schema 路径` | 导出完整机器可读 schema；`-` 表示写到 stdout |
| `--ai --help` | 打印用法 |

> 文件模式最稳妥，推荐 AI 优先使用文件模式。Windows PowerShell 的管道默认可能不是 UTF-8，向 stdin 写中文路径时请直接写 UTF-8 字节（例如 `[Text.Encoding]::UTF8.GetBytes($json)`）；Python 用 `json.dumps(..., ensure_ascii=False).encode("utf-8")`。

## 2. 请求格式

```json
{
  "version": 1,
  "request_id": "可选，原样回显",
  "working_directory": "可选，相对路径的基准目录",
  "dry_run": false,
  "continue_on_error": false,
  "commands": [
    { "id": "可选唯一字符串", "op": "describe" }
  ]
}
```

| 字段 | 约定 |
| --- | --- |
| `version` | 必填整数，必须为 `1` |
| `request_id` | 可选字符串，原样回显到响应的 `request_id` |
| `working_directory` | 可选；请求中相对路径按它解析。缺省为请求文件所在目录；stdin 模式为进程当前目录 |
| `dry_run` | 可选，默认 `false`。为 `true` 时 `merge/retarget/attach` 只校验参数并返回计划，不写输出；`inspect/describe` 仍只读执行 |
| `continue_on_error` | 可选，默认 `false`。默认某条失败后，剩余指令标记 `skipped` 不执行；设为 `true` 则继续执行后续指令 |
| `commands` | 必填，1–128 条命令对象，按顺序执行 |

- 每条命令必须有 `op`，可选 `id`（必须唯一；缺省为 `cmd-1`、`cmd-2`……）。
- 路径可以是绝对路径或相对路径，支持环境变量展开（如 `%TEMP%`）。
- 命令行参数（请求文件、响应文件、schema 路径）按进程当前目录解析；请求内部的路径按 `working_directory` 解析。
- 请求文件最大 8 MB，最多 128 条命令。

## 3. 指令一览

### 3.1 `describe` — 查询能力

无参数。返回本指令集的完整 schema（与 `--ai --schema` 内容相同），不读写 SMD 文件。

```json
{ "id": "cap", "op": "describe" }
```

### 3.2 `inspect` — 只读检查 SMD

| 参数 | 必填 | 说明 |
| --- | --- | --- |
| `path` | 是 | SMD 文件路径 |

返回 `data` 字段：`path`、`size_bytes`、`sha256`、`modified_utc`、`version`、`lines_count`、`nodes_count`、`frames_count`、`triangles_count`、`bone_lines_per_frame_max`、`materials[]`、`nodes[]{index,name,parent}`、`animated`、`model`。

适用于执行前核对骨骼/帧数/三角面，或执行后校验产物。`materials[]` 列出材质名；`triangles_count` 是三角面行数。

```json
{ "id": "check_in", "op": "inspect", "path": "anims\\input.smd" }
```

### 3.3 `merge` — 三文件动画拼接

| 参数 | 必填 | 默认 | 说明 |
| --- | --- | --- | --- |
| `base` | 是 | — | 主骨骼 SMD：提供节点表与静止姿势 |
| `mechanism` | 是 | — | 机件动画：提供 `slide/clip/hammer/silencer/trigger` |
| `body` | 是 | — | 身体动画：提供 `root_motion/wpn/手臂/手指` |
| `output` | 否 | `<base目录>\<base文件名>_reload.smd` | 输出路径；未以 `.smd` 结尾会自动补 `.smd` |
| `scale` | 否 | `1` | 位置放大倍数，必须 `> 0`；只缩放骨骼位置，旋转不变 |
| `overwrite` | 否 | `false` | 输出已存在时是否允许覆盖 |

返回 `data` 字段：`operation`、`output`、`scale`、`overwrite`、`dry_run`、`inputs{base,mechanism,body}`、`output_bytes`、`output_sha256`、`output_lines`、`output_nodes`、`output_frames`、`output_triangles`。

拼接规则：骨骼表用 `base`；`body` 中存在的骨骼逐帧取身体动画；机件骨骼逐帧取 `mechanism`；其余保留 `base` 静止值；帧数为 `mechanism` 与 `body` 帧数的较小值。

```json
{
  "id": "merge_40x",
  "op": "merge",
  "base": "usp_s.smd",
  "mechanism": "anims\\reload_emp.smd",
  "body": "anims\\reload_empty_p.smd",
  "output": "out\\usp_s_reload_40x.smd",
  "scale": 40
}
```

### 3.4 `retarget` — 手臂动作重定向

| 参数 | 必填 | 默认 | 说明 |
| --- | --- | --- | --- |
| `source` | 是 | — | 动作源 SMD（提供手臂动画） |
| `skeleton` | 是 | — | 目标骨架 SMD（提供骨骼结构与静止姿势） |
| `output` | 否 | `<source目录>\<source文件名>_retarget.smd` | 输出路径；未以 `.smd` 结尾自动补 `.smd` |
| `overwrite` | 否 | `false` | 输出已存在时是否允许覆盖 |

返回 `data` 字段：`operation`、`output`、`overwrite`、`dry_run`、`inputs{source,skeleton}`、`output_bytes`、`output_sha256`、`output_lines`、`output_nodes`、`output_frames`、`output_triangles`。

```json
{
  "id": "retarget_arms",
  "op": "retarget",
  "source": "anims\\1.smd",
  "skeleton": "v_sleeve.smd",
  "output": "out\\v_sleeve_reload.smd"
}
```

### 3.5 `attach` — 手臂合并 / 对齐绑定

| 参数 | 必填 | 默认 | 说明 |
| --- | --- | --- | --- |
| `model` | 是 | — | 手套/袖子模型 SMD（提供网格） |
| `skeleton` | 是 | — | 目标骨架 SMD |
| `output` | 否 | `<model目录>\<model文件名>_attach.smd` | 输出路径；未以 `.smd` 结尾自动补 `.smd` |
| `align` | 否 | `true` | 是否按逐骨骼世界矩阵把网格对齐到目标骨架姿势 |
| `overwrite` | 否 | `false` | 输出已存在时是否允许覆盖 |

返回 `data` 字段：`operation`、`output`、`align`、`overwrite`、`dry_run`、`inputs{model,skeleton}`、`output_bytes`、`output_sha256`、`output_lines`、`output_nodes`、`output_frames`、`output_triangles`。

```json
{
  "id": "glove_attach",
  "op": "attach",
  "model": "v_glove.smd",
  "skeleton": "anarchist_test.smd",
  "output": "out\\anarchist_test_aligned.smd",
  "align": true
}
```

## 4. 响应格式

```json
{
  "ok": true,
  "protocol": "smd-ai",
  "protocol_version": 1,
  "tool": { "name": "SMD 动画拼接工具", "version": "2.2.0" },
  "request_id": "my-request",
  "dry_run": false,
  "results": [
    { "index": 0, "id": "check_in", "op": "inspect", "ok": true, "data": { } }
  ],
  "summary": { "total": 1, "succeeded": 1, "failed": 0, "skipped": 0 },
  "error": null,
  "elapsed_ms": 123
}
```

每条结果包含：

| 字段 | 含义 |
| --- | --- |
| `index` | 在 `commands` 中的 0 基下标 |
| `id` / `op` | 指令 id 与操作名 |
| `ok` | 本条是否成功 |
| `data` | 成功时的结果对象 |
| `logs` | 可选；引擎/校验日志数组（有日志时出现） |
| `error` | 失败时为 `{ "code": "...", "message": "..." }` |
| `skipped` | 因前面失败而未执行时为 `true` |

顶层 `ok` 仅在所有指令成功且无 skipped 时为 `true`。`summary` 为 `{total, succeeded, failed, skipped}`。顶层失败时 `error` 为 `{code,message}`，否则为 `null`。

### 4.1 退出码

| 退出码 | 含义 |
| --- | --- |
| `0` | 全部指令成功 |
| `2` | 至少一条指令失败或被 skipped（包含单条指令参数校验失败、输出已存在等） |
| `3` | 请求/协议/调用参数错误（未执行任何写操作） |
| `4` | 接口反射调用失败或内部异常 |
| `5` | 响应/schema 文件写入失败 |

### 4.2 常见错误码

顶层协议错误（退出码 3）：`INVALID_INVOCATION`、`REQUEST_INVALID_JSON`、`REQUEST_INVALID_FORMAT`、`REQUEST_UNSUPPORTED_VERSION`、`REQUEST_TOO_LARGE`、`REQUEST_READ_ERROR`、`REQUEST_INVALID_COMMAND`、`REQUEST_DUPLICATE_ID`、`REQUEST_UNKNOWN_OPERATION`。

单条指令错误（退出码 2）：`INVALID_ARGUMENT`、`FILE_NOT_FOUND`、`OUTPUT_EXISTS`、`OUTPUT_IS_INPUT`、`OUTPUT_IS_DIRECTORY`、`OUTPUT_NOT_CREATED`、`ENGINE_FAILED`、`INVALID_SMD`、`IO_ERROR`、`SKIPPED`、`INTERNAL_ERROR`、`COMMAND_FAILED`。

## 5. 写入行为与安全约束

- `merge` / `retarget` / `attach` 默认 `overwrite=false`；输出已存在时返回 `OUTPUT_EXISTS`（退出码 2），原文件保持不变。要覆盖必须显式传 `"overwrite": true`。
- 输出路径与任何输入路径相同会被拒绝（`OUTPUT_IS_INPUT`）；输出路径是已存在目录会被拒绝（`OUTPUT_IS_DIRECTORY`）。
- 输出先写同目录临时文件，成功后原子替换目标；失败不留下半成品，原有输出保持不变。
- `dry_run=true` 只校验并返回计划，不产生输出文件；可用于执行前确认路径和参数。
- 缺省 `continue_on_error=false`：一条失败后其余标 `skipped`；需要逐条独立处理时设 `true`。
- AI 模式不显示任何窗口、不读取 GUI 输入；失败也不会弹出对话框。

## 6. 推荐调用流程

1. `--ai --schema -` 或 `describe` 获取最新指令集。
2. 用 `inspect` 核对输入文件的 `nodes_count`、`frames_count`、`triangles_count`、`sha256`。
3. 先用 `dry_run: true` 跑一遍，确认解析出的路径和参数。
4. 正式执行；默认不覆盖，需要替换旧产物时显式 `overwrite: true`。
5. 用 `inspect` 检查输出，并比对结果里的 `output_sha256` 与预期参考值。

## 7. PowerShell 最小示例

```powershell
$exe = 'C:\path\to\smd_merge.exe'
$req = @{
  version = 1
  request_id = 'demo'
  working_directory = 'C:\work'
  commands = @(
    @{ id = 'see'; op = 'inspect'; path = 'a.smd' }
  )
} | ConvertTo-Json -Depth 10
$reqPath = Join-Path $PWD 'request.json'
$respPath = Join-Path $PWD 'response.json'
[IO.File]::WriteAllText($reqPath, $req, (New-Object Text.UTF8Encoding($false)))
$p = Start-Process -FilePath $exe -ArgumentList @('--ai', ('"' + $reqPath + '"'), ('"' + $respPath + '"')) -PassThru -Wait
Write-Output ('exit=' + $p.ExitCode)
Get-Content $respPath -Raw -Encoding UTF8 | ConvertFrom-Json
```

## 8. Python 最小示例（stdin/stdout，UTF-8）

```python
import json, subprocess

exe = r"C:\path\to\smd_merge.exe"
req = {
    "version": 1,
    "request_id": "demo",
    "working_directory": r"C:\work",
    "commands": [{"id": "see", "op": "describe"}],
}
data = json.dumps(req, ensure_ascii=False).encode("utf-8")
p = subprocess.run([exe, "--ai", "-", "--stdout"], input=data,
                   stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=300)
resp = json.loads(p.stdout.decode("utf-8-sig"))
print(p.returncode, resp["ok"], resp["summary"])
```

## 9. 验证备注

- 完整 schema 以 `smd_merge.exe --ai --schema -` 实时输出为准；本文件与 `v2.2.0` 构建一致。
- 协议基于文件读写，AI 只需获得输入 SMD 路径与一个可写的输出目录；默认不覆盖已有文件，便于回滚与复核。
