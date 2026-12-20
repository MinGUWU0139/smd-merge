using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

// SMD 动画拼接工具 · AI 指令接口 (protocol: smd-ai/1)
//
// 设计目标：
//   - 不打开任何窗口，不依赖鼠标键盘，直接调用与 GUI 相同的引擎；
//   - 单次调用执行一串有序指令（describe / inspect / merge / retarget / attach）；
//   - 请求与结果是纯 UTF-8 JSON，便于任何 AI/脚本生成与解析；
//   - 写操作默认不覆盖已有文件，且先写临时文件再原子替换，失败不污染旧输出。
//
// 入口由 Crowbar 的 Main.vb 在检测到 --ai 后反射调用 Run(string[] rawArgs)。
public static class SmdAiInterface
{
    public const string Protocol = "smd-ai";
    public const int ProtocolVersion = 1;
    public const string ToolName = "SMD 动画拼接工具";
    public const string ToolVersion = "2.2.0";

    const int MaxRequestBytes = 8 * 1024 * 1024;
    const int MaxCommands = 128;
    const int ExitOk = 0;
    const int ExitCommandFailed = 2;
    const int ExitRequestError = 3;
    const int ExitInternalError = 4;
    const int ExitIoError = 5;

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

    sealed class AiException : Exception
    {
        public readonly string Code;
        public AiException(string code, string message) : base(message) { Code = code; }
    }

    sealed class CommandSpec
    {
        public int Index;
        public string Id;
        public string Op;
        public Dictionary<string, object> Raw;
    }

    // ================= 入口与参数解析 =================

    public static int Run(string[] rawArgs)
    {
        Stopwatch sw = Stopwatch.StartNew();
        string reqArg = null;
        string respArg = null;
        string schemaArg = null;
        bool schemaMode = false;
        bool toStdout = false;
        bool help = false;

        try
        {
            List<string> list = new List<string>();
            for (int i = 1; i < rawArgs.Length; i++) list.Add(rawArgs[i]);
            for (int i = 0; i < list.Count; i++)
            {
                string x = list[i];
                if (x == "--ai") continue;
                if (x == "--help" || x == "-h" || x == "/?") { help = true; continue; }
                if (x == "--stdout") { toStdout = true; continue; }
                if (x == "--schema")
                {
                    schemaMode = true;
                    if (i + 1 < list.Count && !list[i + 1].StartsWith("--")) schemaArg = list[++i];
                    continue;
                }
                if (x == "--response" || x == "--out")
                {
                    if (i + 1 >= list.Count) throw new AiException("INVALID_INVOCATION", x + " 后缺少路径");
                    respArg = list[++i];
                    continue;
                }
                if (x.StartsWith("--"))
                    throw new AiException("INVALID_INVOCATION", "未知选项: " + x);
                if (reqArg == null) reqArg = x;
                else if (respArg == null) respArg = x;
                else throw new AiException("INVALID_INVOCATION", "过多的位置参数: " + x);
            }
        }
        catch (AiException ex)
        {
            WriteStdout(ToJson(FatalEnvelope(null, ex.Code, ex.Message, sw)));
            return ExitRequestError;
        }

        if (help)
        {
            WriteStdout(HelpText());
            return ExitOk;
        }

        if (schemaMode)
        {
            string schemaJson = ToJson(BuildSchema());
            try
            {
                if (string.IsNullOrEmpty(schemaArg) || schemaArg == "-")
                {
                    WriteStdout(schemaJson + "\n");
                    return ExitOk;
                }
                string sp = ResolvePath(schemaArg, Environment.CurrentDirectory);
                EnsureParent(sp);
                File.WriteAllText(sp, schemaJson, Utf8NoBom);
                return ExitOk;
            }
            catch (Exception ex)
            {
                WriteStdout(ToJson(FatalEnvelope(null, "SCHEMA_WRITE_FAILED", ex.Message, sw)));
                return ExitIoError;
            }
        }

        if (reqArg == null)
        {
            AiException missing = new AiException("INVALID_INVOCATION",
                "缺少请求文件。用法: smd_merge.exe --ai <request.json> [response.json]；帮助: --ai --help");
            return DeliverFatal(null, missing, null, true, sw);
        }

        string reqFull = null;
        string respPath = null;
        bool respStdout = false;
        try
        {
            if (reqArg != "-") reqFull = ResolvePath(reqArg, Environment.CurrentDirectory);
            if (toStdout || respArg == "-" || (reqArg == "-" && respArg == null)) respStdout = true;
            else if (respArg != null) respPath = ResolvePath(respArg, Environment.CurrentDirectory);
            else if (reqFull == null) respStdout = true;
            else
            {
                string dir = Path.GetDirectoryName(reqFull);
                string stem = Path.GetFileNameWithoutExtension(reqFull);
                respPath = Path.Combine(dir, stem + ".response.json");
            }
            if (!respStdout && reqFull != null && string.Equals(reqFull, respPath, StringComparison.OrdinalIgnoreCase))
                throw new AiException("INVALID_INVOCATION", "响应文件不能与请求文件相同");
        }
        catch (Exception ex)
        {
            AiException ae = ex as AiException;
            if (ae == null) ae = new AiException("INVALID_INVOCATION", "路径无效: " + ex.Message);
            return DeliverFatal(null, ae, null, true, sw);
        }

        string requestText;
        try
        {
            if (reqArg == "-")
            {
                requestText = ReadStdinUtf8();
            }
            else
            {
                FileInfo fi = new FileInfo(reqFull);
                if (!fi.Exists) throw new AiException("REQUEST_READ_ERROR", "找不到请求文件: " + reqFull);
                if (fi.Length > MaxRequestBytes)
                    throw new AiException("REQUEST_TOO_LARGE", "请求文件超过 8 MB 限制");
                requestText = File.ReadAllText(reqFull, Encoding.UTF8);
            }
        }
        catch (AiException ex) { return DeliverFatal(null, ex, respPath, respStdout, sw); }
        catch (Exception ex)
        {
            return DeliverFatal(null, new AiException("REQUEST_READ_ERROR", "读取请求失败: " + ex.Message),
                respPath, respStdout, sw);
        }

        // ---------- 解析与校验请求（此阶段不产生任何写操作的副作用） ----------
        string requestId = null;
        bool continueOnError = false;
        bool dryRun = false;
        List<CommandSpec> specs = null;
        try
        {
            object parsed;
            try { parsed = CreateJson().DeserializeObject(requestText); }
            catch (Exception ex) { throw new AiException("REQUEST_INVALID_JSON", "JSON 解析失败: " + ex.Message); }
            Dictionary<string, object> request = parsed as Dictionary<string, object>;
            if (request == null)
                throw new AiException("REQUEST_INVALID_FORMAT", "请求根节点必须是 JSON 对象");

            object vObj;
            if (!request.TryGetValue("version", out vObj))
                throw new AiException("REQUEST_INVALID_FORMAT", "缺少 version 字段（必须为 1）");
            double version = AsNumber(vObj, "version");
            if (version != 1.0)
                throw new AiException("REQUEST_UNSUPPORTED_VERSION", "不支持的 version: " + version + "（当前仅支持 1）");

            if (request.ContainsKey("request_id") && request["request_id"] != null)
            {
                if (!(request["request_id"] is string))
                    throw new AiException("REQUEST_INVALID_FORMAT", "request_id 必须是字符串");
                requestId = (string)request["request_id"];
                if (requestId.Length > 256) throw new AiException("REQUEST_INVALID_FORMAT", "request_id 过长（最多 256 字符）");
            }

            continueOnError = ReqBool(request, "continue_on_error", false);
            dryRun = ReqBool(request, "dry_run", false);

            string reqBaseDir = reqArg == "-" ? Environment.CurrentDirectory : Path.GetDirectoryName(reqFull);
            string wd = reqBaseDir;
            if (request.ContainsKey("working_directory") && request["working_directory"] != null)
            {
                if (!(request["working_directory"] is string))
                    throw new AiException("REQUEST_INVALID_FORMAT", "working_directory 必须是字符串");
                string w = (string)request["working_directory"];
                if (w.Length == 0) throw new AiException("REQUEST_INVALID_FORMAT", "working_directory 不能为空");
                wd = ResolvePath(w, reqBaseDir);
                if (!Directory.Exists(wd))
                    throw new AiException("REQUEST_INVALID_FORMAT", "working_directory 不存在: " + wd);
            }

            object cObj;
            if (!request.TryGetValue("commands", out cObj))
                throw new AiException("REQUEST_INVALID_FORMAT", "缺少 commands 数组");
            object[] commands = cObj as object[];
            if (commands == null)
                throw new AiException("REQUEST_INVALID_FORMAT", "commands 必须是数组");
            if (commands.Length < 1 || commands.Length > MaxCommands)
                throw new AiException("REQUEST_INVALID_FORMAT", "commands 条数必须在 1.." + MaxCommands + " 之间");

            specs = new List<CommandSpec>();
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < commands.Length; i++)
            {
                Dictionary<string, object> cmd = commands[i] as Dictionary<string, object>;
                if (cmd == null)
                    throw new AiException("REQUEST_INVALID_COMMAND", "commands[" + i + "] 必须是 JSON 对象");
                object opObj;
                if (!cmd.TryGetValue("op", out opObj) || !(opObj is string) || ((string)opObj).Trim().Length == 0)
                    throw new AiException("REQUEST_INVALID_COMMAND", "commands[" + i + "].op 必须是非空字符串");
                string op = ((string)opObj).Trim().ToLowerInvariant();
                if (op != "describe" && op != "inspect" && op != "merge" && op != "retarget" && op != "attach")
                    throw new AiException("REQUEST_UNKNOWN_OPERATION", "commands[" + i + "].op 不支持: " + op);
                string id = "cmd-" + (i + 1);
                if (cmd.ContainsKey("id") && cmd["id"] != null)
                {
                    if (!(cmd["id"] is string))
                        throw new AiException("REQUEST_INVALID_COMMAND", "commands[" + i + "].id 必须是字符串");
                    id = (string)cmd["id"];
                    if (id.Length == 0 || id.Length > 128)
                        throw new AiException("REQUEST_INVALID_COMMAND", "commands[" + i + "].id 长度必须为 1..128");
                }
                if (!ids.Add(id))
                    throw new AiException("REQUEST_DUPLICATE_ID", "指令 id 重复: " + id);
                CommandSpec spec = new CommandSpec();
                spec.Index = i; spec.Id = id; spec.Op = op; spec.Raw = cmd;
                specs.Add(spec);
            }
        }
        catch (AiException ex) { return DeliverFatal(requestId, ex, respPath, respStdout, sw); }
        catch (Exception ex)
        {
            return DeliverFatal(requestId, new AiException("REQUEST_INVALID_FORMAT", ex.Message),
                respPath, respStdout, sw);
        }

        // ---------- 顺序执行 ----------
        Dictionary<string, object> env = NewEnvelope(requestId, dryRun);
        List<object> results = new List<object>();
        int succeeded = 0, failed = 0, skipped = 0;
        bool stop = false;
        string wdExec = reqArg == "-" ? Environment.CurrentDirectory : Path.GetDirectoryName(reqFull);
        if (requestHasWorkingDirectory(requestText, wdExec)) wdExec = ResolveWorkingDirectory(requestText, wdExec);

        foreach (CommandSpec spec in specs)
        {
            Dictionary<string, object> res = new Dictionary<string, object>();
            res["index"] = spec.Index; res["id"] = spec.Id; res["op"] = spec.Op;
            if (stop)
            {
                res["ok"] = false;
                res["skipped"] = true;
                res["error"] = ErrObj("SKIPPED", "前一条指令失败，本条未执行");
                results.Add(res);
                skipped++;
                continue;
            }
            List<string> logs = new List<string>();
            try
            {
                Dictionary<string, object> data = ExecuteCommand(spec, wdExec, dryRun, logs);
                res["ok"] = true;
                res["data"] = data;
                succeeded++;
            }
            catch (AiException ex)
            {
                res["ok"] = false;
                res["error"] = ErrObj(ex.Code, ex.Message);
                failed++;
                if (!continueOnError) stop = true;
            }
            catch (Exception ex)
            {
                res["ok"] = false;
                res["error"] = ErrObj("INTERNAL_ERROR", ex.Message);
                failed++;
                if (!continueOnError) stop = true;
            }
            if (logs.Count > 0) res["logs"] = new List<string>(logs);
            results.Add(res);
        }

        env["results"] = results;
        Dictionary<string, object> summary = new Dictionary<string, object>();
        summary["total"] = specs.Count; summary["succeeded"] = succeeded;
        summary["failed"] = failed; summary["skipped"] = skipped;
        env["summary"] = summary;
        int exitCode = ExitOk;
        if (failed > 0 || skipped > 0)
        {
            env["ok"] = false;
            env["error"] = ErrObj("COMMAND_FAILED", "有一条或多条指令失败，详见 results");
            exitCode = ExitCommandFailed;
        }
        env["elapsed_ms"] = sw.ElapsedMilliseconds;
        if (!TryWriteEnvelope(env, respPath, respStdout)) return ExitIoError;
        return exitCode;
    }

    // ================= 指令分发 =================

    static Dictionary<string, object> ExecuteCommand(CommandSpec spec, string wd, bool dryRun, List<string> logs)
    {
        switch (spec.Op)
        {
            case "describe": return BuildSchema();
            case "inspect": return ExecuteInspect(spec.Raw, wd);
            case "merge": return ExecuteMerge(spec.Raw, wd, dryRun, logs);
            case "retarget": return ExecuteRetarget(spec.Raw, wd, dryRun, logs);
            case "attach": return ExecuteAttach(spec.Raw, wd, dryRun, logs);
        }
        throw new AiException("REQUEST_UNKNOWN_OPERATION", "不支持的指令: " + spec.Op);
    }

    static Dictionary<string, object> ExecuteInspect(Dictionary<string, object> cmd, string wd)
    {
        string path = ResolvePath(CmdString(cmd, "path", true, null), wd);
        if (!File.Exists(path)) throw new AiException("FILE_NOT_FOUND", "文件不存在: " + path);
        return InspectSmd(path);
    }

    static Dictionary<string, object> ExecuteMerge(Dictionary<string, object> cmd, string wd, bool dryRun, List<string> logs)
    {
        string basePath = ResolvePath(CmdString(cmd, "base", true, null), wd);
        string mechPath = ResolvePath(CmdString(cmd, "mechanism", true, null), wd);
        string bodyPath = ResolvePath(CmdString(cmd, "body", true, null), wd);
        RequireFile(basePath, "主骨骼 base ");
        RequireFile(mechPath, "机件动画 mechanism ");
        RequireFile(bodyPath, "身体动画 body ");

        string outRaw = CmdString(cmd, "output", false, null);
        string outp = outRaw == null
            ? SmdMergeApp.DefaultOutput(basePath)
            : ResolvePath(outRaw, wd);
        outp = SmdMergeApp.EnsureSmdExt(outp);
        double scale = CmdDouble(cmd, "scale", 1.0);
        if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0.0)
            throw new AiException("INVALID_ARGUMENT", "scale 必须是大于 0 的有限数值");
        bool overwrite = CmdBool(cmd, "overwrite", false);
        string[] inputs = new string[] { basePath, mechPath, bodyPath };
        ValidateOutputTarget(outp, inputs, overwrite);

        Dictionary<string, object> data = new Dictionary<string, object>();
        data["operation"] = "merge";
        data["output"] = outp;
        data["scale"] = scale;
        data["overwrite"] = overwrite;
        data["dry_run"] = dryRun;
        data["inputs"] = MakeInputs("base", basePath, "mechanism", mechPath, "body", bodyPath);

        if (dryRun)
        {
            logs.Add("[dry-run] 校验通过，未执行 merge；将写入: " + outp);
            return data;
        }

        string tempOut = MakeTempPath(outp);
        try
        {
            int code = SmdMergeApp.MergeFiles(new List<string>(new string[] { basePath, mechPath, bodyPath, tempOut }),
                scale, delegate(string s) { logs.Add(s); });
            if (code != 0)
                throw new AiException("ENGINE_FAILED", LastLog(logs, "拼接引擎返回失败"));
            if (!File.Exists(tempOut))
                throw new AiException("OUTPUT_NOT_CREATED", "拼接引擎未产生输出文件");
            CommitTemp(tempOut, outp, overwrite);
        }
        finally
        {
            try { if (File.Exists(tempOut)) File.Delete(tempOut); } catch { }
        }
        AddOutputMetadata(data, InspectSmd(outp));
        return data;
    }

    static Dictionary<string, object> ExecuteAttach(Dictionary<string, object> cmd, string wd, bool dryRun, List<string> logs)
    {
        string modelPath = ResolvePath(CmdString(cmd, "model", true, null), wd);
        string skeletonPath = ResolvePath(CmdString(cmd, "skeleton", true, null), wd);
        RequireFile(modelPath, "手套/袖子模型 model ");
        RequireFile(skeletonPath, "目标骨架 skeleton ");

        string outRaw = CmdString(cmd, "output", false, null);
        string outp = outRaw == null
            ? SmdMergeApp.DefaultAttachOutput(modelPath)
            : ResolvePath(outRaw, wd);
        outp = SmdMergeApp.EnsureSmdExt(outp);
        bool align = CmdBool(cmd, "align", true);
        bool overwrite = CmdBool(cmd, "overwrite", false);
        string[] inputs = new string[] { modelPath, skeletonPath };
        ValidateOutputTarget(outp, inputs, overwrite);

        Dictionary<string, object> data = new Dictionary<string, object>();
        data["operation"] = "attach";
        data["output"] = outp;
        data["align"] = align;
        data["overwrite"] = overwrite;
        data["dry_run"] = dryRun;
        data["inputs"] = MakeInputs("model", modelPath, "skeleton", skeletonPath);

        if (dryRun)
        {
            logs.Add("[dry-run] 校验通过，未执行 attach；将写入: " + outp);
            return data;
        }

        string tempOut = MakeTempPath(outp);
        try
        {
            GloveAttach.Run(modelPath, skeletonPath, tempOut, align, delegate(string s) { logs.Add(s); });
            if (!File.Exists(tempOut))
                throw new AiException("OUTPUT_NOT_CREATED", "手臂合并引擎未产生输出文件");
            CommitTemp(tempOut, outp, overwrite);
        }
        catch (AiException) { throw; }
        catch (Exception ex)
        {
            logs.Add("错误: " + ex.Message);
            throw new AiException("ENGINE_FAILED", ex.Message);
        }
        finally
        {
            try { if (File.Exists(tempOut)) File.Delete(tempOut); } catch { }
        }
        AddOutputMetadata(data, InspectSmd(outp));
        return data;
    }

    static Dictionary<string, object> ExecuteRetarget(Dictionary<string, object> cmd, string wd, bool dryRun, List<string> logs)
    {
        string srcPath = ResolvePath(CmdString(cmd, "source", true, null), wd);
        string tgtPath = ResolvePath(CmdString(cmd, "skeleton", true, null), wd);
        RequireFile(srcPath, "动作源 source ");
        RequireFile(tgtPath, "目标骨架 skeleton ");

        string outRaw = CmdString(cmd, "output", false, null);
        string outp = outRaw == null
            ? SmdMergeApp.DefaultRetargetOutput(srcPath)
            : ResolvePath(outRaw, wd);
        outp = SmdMergeApp.EnsureSmdExt(outp);
        bool overwrite = CmdBool(cmd, "overwrite", false);
        string[] inputs = new string[] { srcPath, tgtPath };
        ValidateOutputTarget(outp, inputs, overwrite);

        Dictionary<string, object> data = new Dictionary<string, object>();
        data["operation"] = "retarget";
        data["output"] = outp;
        data["overwrite"] = overwrite;
        data["dry_run"] = dryRun;
        data["inputs"] = MakeInputs("source", srcPath, "skeleton", tgtPath);

        if (dryRun)
        {
            logs.Add("[dry-run] 校验通过，未执行 retarget；将写入: " + outp);
            return data;
        }

        string tempOut = MakeTempPath(outp);
        try
        {
            SleeveRetarget.Run(srcPath, tgtPath, tempOut, delegate(string s) { logs.Add(s); });
            if (!File.Exists(tempOut))
                throw new AiException("OUTPUT_NOT_CREATED", "手臂重定向引擎未产生输出文件");
            CommitTemp(tempOut, outp, overwrite);
        }
        catch (AiException) { throw; }
        catch (Exception ex)
        {
            logs.Add("错误: " + ex.Message);
            throw new AiException("ENGINE_FAILED", ex.Message);
        }
        finally
        {
            try { if (File.Exists(tempOut)) File.Delete(tempOut); } catch { }
        }
        AddOutputMetadata(data, InspectSmd(outp));
        return data;
    }

    // ================= 输出/参数通用工具 =================

    static Dictionary<string, object> MakeInputs(params string[] kv)
    {
        Dictionary<string, object> d = new Dictionary<string, object>();
        for (int i = 0; i + 1 < kv.Length; i += 2) d[kv[i]] = kv[i + 1];
        return d;
    }

    static void AddOutputMetadata(Dictionary<string, object> data, Dictionary<string, object> info)
    {
        data["output"] = info["path"];
        data["output_bytes"] = info["size_bytes"];
        data["output_sha256"] = info["sha256"];
        data["output_lines"] = info["lines_count"];
        data["output_nodes"] = info["nodes_count"];
        data["output_frames"] = info["frames_count"];
        data["output_triangles"] = info["triangles_count"];
    }

    static string LastLog(List<string> logs, string fallback)
    {
        for (int i = logs.Count - 1; i >= 0; i--)
            if (!string.IsNullOrEmpty(logs[i])) return logs[i];
        return fallback;
    }

    static void RequireFile(string path, string label)
    {
        if (!File.Exists(path)) throw new AiException("FILE_NOT_FOUND", label + "不存在: " + path);
    }

    static void ValidateOutputTarget(string outp, string[] inputs, bool overwrite)
    {
        foreach (string p in inputs)
            if (string.Equals(p, outp, StringComparison.OrdinalIgnoreCase))
                throw new AiException("OUTPUT_IS_INPUT", "输出文件不能与输入文件相同: " + outp);
        if (Directory.Exists(outp))
            throw new AiException("OUTPUT_IS_DIRECTORY", "输出路径是一个目录: " + outp);
        if (File.Exists(outp) && !overwrite)
            throw new AiException("OUTPUT_EXISTS", "输出文件已存在；如要覆盖请显式设置 \"overwrite\": true → " + outp);
    }

    static string MakeTempPath(string outp)
    {
        string dir = Path.GetDirectoryName(outp);
        if (string.IsNullOrEmpty(dir)) dir = Environment.CurrentDirectory;
        Directory.CreateDirectory(dir);
        string name = Path.GetFileNameWithoutExtension(outp);
        return Path.Combine(dir, "." + name + ".ai-" + Guid.NewGuid().ToString("N") + ".smd");
    }

    static void CommitTemp(string temp, string target, bool overwrite)
    {
        try
        {
            if (File.Exists(target))
            {
                if (!overwrite) throw new AiException("OUTPUT_EXISTS", "输出文件已存在: " + target);
                try { File.Replace(temp, target, null, true); }
                catch
                {
                    File.Copy(temp, target, true);
                    File.Delete(temp);
                }
            }
            else
            {
                File.Move(temp, target);
            }
        }
        catch (AiException) { throw; }
        catch (Exception ex) { throw new AiException("IO_ERROR", "写入输出文件失败: " + ex.Message); }
    }

    static string CmdString(Dictionary<string, object> cmd, string key, bool required, string def)
    {
        object v;
        if (!cmd.TryGetValue(key, out v) || v == null)
        {
            if (required) throw new AiException("INVALID_ARGUMENT", "缺少必填参数: " + key);
            return def;
        }
        string s = v as string;
        if (s == null) throw new AiException("INVALID_ARGUMENT", "参数 " + key + " 必须是字符串");
        if (required && s.Trim().Length == 0)
            throw new AiException("INVALID_ARGUMENT", "参数 " + key + " 不能为空");
        return s;
    }

    static bool CmdBool(Dictionary<string, object> cmd, string key, bool def)
    {
        object v;
        if (!cmd.TryGetValue(key, out v) || v == null) return def;
        if (!(v is bool)) throw new AiException("INVALID_ARGUMENT", "参数 " + key + " 必须是 true/false");
        return (bool)v;
    }

    static double CmdDouble(Dictionary<string, object> cmd, string key, double def)
    {
        object v;
        if (!cmd.TryGetValue(key, out v) || v == null) return def;
        return AsNumber(v, key);
    }

    static double AsNumber(object v, string name)
    {
        if (v == null || v is bool || v is string)
            throw new AiException("INVALID_ARGUMENT", "参数 " + name + " 必须是数值");
        try { return Convert.ToDouble(v, Inv); }
        catch { throw new AiException("INVALID_ARGUMENT", "参数 " + name + " 必须是数值"); }
    }

    static bool ReqBool(Dictionary<string, object> request, string key, bool def)
    {
        object v;
        if (!request.TryGetValue(key, out v) || v == null) return def;
        if (!(v is bool)) throw new AiException("REQUEST_INVALID_FORMAT", key + " 必须是 true/false");
        return (bool)v;
    }

    static string ResolvePath(string raw, string baseDir)
    {
        if (raw == null) throw new AiException("INVALID_ARGUMENT", "路径为空");
        string s = Environment.ExpandEnvironmentVariables(raw);
        if (s.IndexOf('\0') >= 0) throw new AiException("INVALID_ARGUMENT", "路径包含非法字符");
        try
        {
            return Path.IsPathRooted(s) ? Path.GetFullPath(s) : Path.GetFullPath(Path.Combine(baseDir, s));
        }
        catch (Exception ex)
        {
            throw new AiException("INVALID_ARGUMENT", "路径无效: " + raw + " (" + ex.Message + ")");
        }
    }

    static void EnsureParent(string path)
    {
        string dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }

    // request-level working_directory is parsed once in Run; these helpers keep ExecuteCommand's wd parameter.
    static bool requestHasWorkingDirectory(string requestText, string fallback)
    {
        Dictionary<string, object> req = CreateJson().DeserializeObject(requestText) as Dictionary<string, object>;
        return req != null && req.ContainsKey("working_directory") && req["working_directory"] != null;
    }

    static string ResolveWorkingDirectory(string requestText, string fallback)
    {
        Dictionary<string, object> req = CreateJson().DeserializeObject(requestText) as Dictionary<string, object>;
        string w = (string)req["working_directory"];
        return ResolvePath(w, fallback);
    }

    // ================= SMD 只读检查 =================

    static Dictionary<string, object> InspectSmd(string path)
    {
        try
        {
            FileInfo fi = new FileInfo(path);
            string sha = ComputeSha256(path);
            List<object> nodes = new List<object>();
            List<string> materials = new List<string>();
            HashSet<string> matSet = new HashSet<string>(StringComparer.Ordinal);
            int frames = 0, triangles = 0, linesCount = 0, maxBones = 0, curBones = 0;
            string firstNonEmpty = null;
            int state = 0;
            using (StreamReader sr = new StreamReader(path, Encoding.UTF8, true))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    linesCount++;
                    string t = line.Trim();
                    if (firstNonEmpty == null && t.Length > 0) firstNonEmpty = t;
                    if (state == 0)
                    {
                        if (t.Equals("nodes", StringComparison.OrdinalIgnoreCase)) state = 1;
                        continue;
                    }
                    if (state == 1)
                    {
                        if (t.Equals("end", StringComparison.OrdinalIgnoreCase)) { state = 2; continue; }
                        if (t.Length > 0) nodes.Add(ParseNodeLine(t));
                        continue;
                    }
                    if (state == 2)
                    {
                        if (t.Equals("skeleton", StringComparison.OrdinalIgnoreCase)) state = 3;
                        continue;
                    }
                    if (state == 3)
                    {
                        if (t.Equals("end", StringComparison.OrdinalIgnoreCase))
                        {
                            if (curBones > maxBones) maxBones = curBones;
                            curBones = 0;
                            state = 4;
                            continue;
                        }
                        if (t.Length == 0) continue;
                        if (t.StartsWith("time", StringComparison.OrdinalIgnoreCase) && t.Length > 4 && char.IsWhiteSpace(t[4]))
                        {
                            if (curBones > maxBones) maxBones = curBones;
                            curBones = 0;
                            frames++;
                        }
                        else curBones++;
                        continue;
                    }
                    if (state == 4)
                    {
                        if (t.Equals("triangles", StringComparison.OrdinalIgnoreCase)) state = 5;
                        continue;
                    }
                    if (state == 5)
                    {
                        if (t.Equals("end", StringComparison.OrdinalIgnoreCase)) { state = 6; continue; }
                        if (t.Length == 0) continue;
                        // SMD 的 triangles 段里，同一个材质名可以只出现一次，随后跟多条
                        // 三角形数据行（Valve 模型常见：一个材质 + 任意条三角线）。
                        // 因此不能按“材质/数据交替”判断；用行本身的格式区分。
                        if (IsTriangleDataLine(t)) triangles++;
                        else if (matSet.Add(t)) materials.Add(t);
                    }
                }
            }
            if (firstNonEmpty == null || !firstNonEmpty.StartsWith("version", StringComparison.OrdinalIgnoreCase))
                throw new AiException("INVALID_SMD", "不是有效的 SMD（缺少 version 头）: " + path);
            if (state < 2) throw new AiException("INVALID_SMD", "SMD 缺少完整的 nodes 段: " + path);
            if (state < 3) throw new AiException("INVALID_SMD", "SMD 缺少 skeleton 段: " + path);
            materials.Sort(StringComparer.Ordinal);

            Dictionary<string, object> data = new Dictionary<string, object>();
            data["path"] = path;
            data["size_bytes"] = fi.Length;
            data["sha256"] = sha;
            data["modified_utc"] = fi.LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", Inv);
            data["version"] = firstNonEmpty;
            data["lines_count"] = linesCount;
            data["nodes_count"] = nodes.Count;
            data["frames_count"] = frames;
            data["triangles_count"] = triangles;
            data["bone_lines_per_frame_max"] = maxBones;
            data["materials"] = materials;
            data["nodes"] = nodes;
            data["animated"] = frames > 1;
            data["model"] = triangles > 0;
            return data;
        }
        catch (AiException) { throw; }
        catch (Exception ex) { throw new AiException("IO_ERROR", "读取 SMD 失败: " + ex.Message); }
    }

    static object ParseNodeLine(string t)
    {
        int q1 = t.IndexOf('"');
        int q2 = t.LastIndexOf('"');
        if (q1 < 0 || q2 <= q1) throw new AiException("INVALID_SMD", "无效的节点行: " + t);
        string a = t.Substring(0, q1).Trim();
        string nm = t.Substring(q1 + 1, q2 - q1 - 1);
        string b = t.Substring(q2 + 1).Trim();
        int idx, par;
        if (!int.TryParse(a, NumberStyles.Integer, Inv, out idx) ||
            !int.TryParse(b, NumberStyles.Integer, Inv, out par))
            throw new AiException("INVALID_SMD", "无效的节点行: " + t);
        Dictionary<string, object> d = new Dictionary<string, object>();
        d["index"] = idx; d["name"] = nm; d["parent"] = par;
        return d;
    }

    // 三角形数据行形如：
    //   <骨骼索引> x y z nx ny nz u v <linkCount> [linkBone linkWeight]...
    // 至少 9 个字段，第 1 个为整数骨骼索引，第 2 个为浮点数。
    static bool IsTriangleDataLine(string t)
    {
        string[] p = t.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (p.Length < 9) return false;
        int bone;
        double first;
        if (!int.TryParse(p[0], NumberStyles.Integer, Inv, out bone)) return false;
        if (!double.TryParse(p[1], NumberStyles.Float, Inv, out first)) return false;
        double v;
        for (int i = 2; i <= 8; i++)
            if (!double.TryParse(p[i], NumberStyles.Float, Inv, out v)) return false;
        return true;
    }

    static string ComputeSha256(string path)
    {
        using (FileStream fs = File.OpenRead(path))
        using (SHA256 sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(fs);
            StringBuilder sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2", Inv));
            return sb.ToString();
        }
    }

    // ================= JSON / 响应 / 标准流 =================

    static JavaScriptSerializer CreateJson()
    {
        JavaScriptSerializer s = new JavaScriptSerializer();
        s.MaxJsonLength = 64 * 1024 * 1024;
        s.RecursionLimit = 64;
        return s;
    }

    static string ToJson(object o) { return CreateJson().Serialize(o); }

    static Dictionary<string, object> ToolInfo()
    {
        Dictionary<string, object> t = new Dictionary<string, object>();
        t["name"] = ToolName; t["version"] = ToolVersion;
        return t;
    }

    static Dictionary<string, object> ErrObj(string code, string message)
    {
        Dictionary<string, object> e = new Dictionary<string, object>();
        e["code"] = code; e["message"] = message; return e;
    }

    static Dictionary<string, object> NewEnvelope(string requestId, bool dryRun)
    {
        Dictionary<string, object> env = new Dictionary<string, object>();
        env["ok"] = true;
        env["protocol"] = Protocol;
        env["protocol_version"] = ProtocolVersion;
        env["tool"] = ToolInfo();
        env["request_id"] = requestId;
        env["dry_run"] = dryRun;
        env["results"] = new List<object>();
        env["summary"] = new Dictionary<string, object>();
        env["error"] = null;
        env["elapsed_ms"] = 0;
        return env;
    }

    static Dictionary<string, object> FatalEnvelope(string requestId, string code, string message, Stopwatch sw)
    {
        Dictionary<string, object> env = NewEnvelope(requestId, false);
        env["ok"] = false;
        env["error"] = ErrObj(code, message);
        env["elapsed_ms"] = sw.ElapsedMilliseconds;
        return env;
    }

    static int DeliverFatal(string requestId, AiException ex, string respPath, bool respStdout, Stopwatch sw)
    {
        Dictionary<string, object> env = FatalEnvelope(requestId, ex.Code, ex.Message, sw);
        if (!TryWriteEnvelope(env, respPath, respStdout)) return ExitIoError;
        return ExitRequestError;
    }

    static bool TryWriteEnvelope(Dictionary<string, object> env, string respPath, bool respStdout)
    {
        string json;
        try { json = ToJson(env); }
        catch (Exception ex)
        {
            try
            {
                Dictionary<string, object> fallback = FatalEnvelope(null, "SERIALIZE_FAILED", ex.Message, Stopwatch.StartNew());
                string s = ToJson(fallback);
                if (respStdout) WriteStdout(s + "\n");
                else if (respPath != null) { EnsureParent(respPath); File.WriteAllText(respPath, s, Utf8NoBom); }
                else WriteStdout(s + "\n");
            }
            catch { }
            return false;
        }
        try
        {
            if (respStdout) WriteStdout(json + "\n");
            else if (respPath != null)
            {
                EnsureParent(respPath);
                File.WriteAllText(respPath, json, Utf8NoBom);
            }
            else WriteStdout(json + "\n");
            return true;
        }
        catch { return false; }
    }

    static void WriteStdout(string text)
    {
        try
        {
            byte[] bytes = Utf8NoBom.GetBytes(text);
            using (Stream s = Console.OpenStandardOutput())
            {
                s.Write(bytes, 0, bytes.Length);
                s.Flush();
            }
        }
        catch { }
    }

    static string ReadStdinUtf8()
    {
        using (Stream s = Console.OpenStandardInput())
        using (StreamReader r = new StreamReader(s, Encoding.UTF8, true))
            return r.ReadToEnd();
    }

    static string HelpText()
    {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("SMD 动画拼接工具 - AI 指令接口 (smd-ai/1)");
        sb.AppendLine("用法:");
        sb.AppendLine("  smd_merge.exe --ai <请求.json> [响应.json]      文件模式（推荐）");
        sb.AppendLine("  smd_merge.exe --ai <请求.json> --stdout         响应写到 stdout");
        sb.AppendLine("  smd_merge.exe --ai - --stdout                 请求从 stdin 读、响应写 stdout");
        sb.AppendLine("  smd_merge.exe --ai --schema <schema.json>     导出完整指令集 schema");
        sb.AppendLine("  smd_merge.exe --ai --schema -                 把 schema 写到 stdout");
        sb.AppendLine("不指定响应路径时默认写入 <请求文件名>.response.json。");
        sb.AppendLine("指令: describe / inspect / merge / retarget / attach。详见 AI指令集.md 或 --ai --schema。");
        return sb.ToString();
    }

    // ================= 指令集 schema =================

    static Dictionary<string, object> Param(string type, bool required, object def, string desc)
    {
        Dictionary<string, object> p = new Dictionary<string, object>();
        p["type"] = type; p["required"] = required;
        if (def != null) p["default"] = def;
        p["description"] = desc;
        return p;
    }

    static Dictionary<string, object> BuildSchema()
    {
        Dictionary<string, object> s = new Dictionary<string, object>();
        s["protocol"] = Protocol;
        s["protocol_version"] = ProtocolVersion;
        s["tool"] = ToolInfo();
        s["summary"] = "SMD 动画拼接工具的 AI 指令接口：读取 UTF-8 JSON 指令序列，依次调用拼接 / 手臂重定向 / 手臂合并引擎，输出结构化 JSON 结果。";
        s["usage"] = new List<string>(new string[] {
            "smd_merge.exe --ai <请求.json> [响应.json]",
            "smd_merge.exe --ai <请求.json> --stdout",
            "smd_merge.exe --ai - --stdout",
            "smd_merge.exe --ai --schema <schema.json>",
            "smd_merge.exe --ai --schema -"
        });
        s["encoding"] = "UTF-8（响应输出无 BOM）";
        s["default_response_path"] = "未指定响应路径时：<请求文件名去扩展名>.response.json，位于请求文件同目录";

        Dictionary<string, object> req = new Dictionary<string, object>();
        req["version"] = "整数，必须为 1";
        req["request_id"] = Param("string", false, null, "可选；原样回显到响应 request_id");
        req["working_directory"] = Param("string", false, null, "可选；请求中相对路径的基准目录。默认请求文件所在目录（stdin 模式为当前目录）");
        req["dry_run"] = Param("boolean", false, false, "可选；为 true 时只校验参数并返回计划，不执行 merge/retarget/attach 写操作（inspect/describe 仍只读执行）");
        req["continue_on_error"] = Param("boolean", false, false, "可选；默认 false：某条指令失败后，剩余指令标记 skipped 不执行");
        req["commands"] = "命令对象数组，1.." + MaxCommands + " 条，按顺序执行";
        s["request"] = req;
        s["command_shape"] = "{ \"id\": \"可选唯一字符串，缺省为 cmd-1…\", \"op\": \"describe|inspect|merge|retarget|attach\", ...该操作的参数 }";

        Dictionary<string, object> ops = new Dictionary<string, object>();

        Dictionary<string, object> describe = new Dictionary<string, object>();
        describe["description"] = "返回本指令集 schema（能力、参数、返回字段、错误码、用法）。不读写文件。";
        describe["parameters"] = new Dictionary<string, object>();
        describe["result"] = "schema 对象（与 --ai --schema 输出相同）";
        ops["describe"] = describe;

        Dictionary<string, object> inspect = new Dictionary<string, object>();
        inspect["description"] = "只读检查单个 SMD 文本文件：节点表、帧数、三角面数、材质、SHA-256 等，用于执行前规划与执行后验证。";
        Dictionary<string, object> ip = new Dictionary<string, object>();
        ip["path"] = Param("string", true, null, "SMD 文件路径；相对路径按 working_directory 解析，支持环境变量展开");
        inspect["parameters"] = ip;
        inspect["result_fields"] = new List<string>(new string[] {
            "path", "size_bytes", "sha256", "modified_utc", "version", "lines_count",
            "nodes_count", "frames_count", "triangles_count", "bone_lines_per_frame_max",
            "materials[]", "nodes[]{index,name,parent}", "animated", "model"
        });
        ops["inspect"] = inspect;

        Dictionary<string, object> merge = new Dictionary<string, object>();
        merge["description"] = "三文件动画拼接：以 base（主骨骼）提供节点表与静止姿势；mechanism 提供 slide/clip/hammer/silencer/trigger；body 提供 root_motion/wpn/手臂/手指。scale 只缩放位置，旋转不变。结果先写同目录临时文件，成功后原子替换目标。";
        Dictionary<string, object> mp = new Dictionary<string, object>();
        mp["base"] = Param("string", true, null, "主骨骼 SMD（提供节点表）");
        mp["mechanism"] = Param("string", true, null, "机件动画 SMD");
        mp["body"] = Param("string", true, null, "身体动画 SMD");
        mp["output"] = Param("string", false, null, "输出 SMD 路径；缺省 <base目录>\\<base文件名>_reload.smd。未以 .smd 结尾时自动补 .smd");
        mp["scale"] = Param("number", false, 1.0, "位置放大倍数，必须 > 0；只作用于骨骼位置，旋转不变");
        mp["overwrite"] = Param("boolean", false, false, "输出已存在时是否允许覆盖；默认 false 返回 OUTPUT_EXISTS");
        merge["parameters"] = mp;
        merge["result_fields"] = new List<string>(new string[] {
            "operation", "output", "scale", "overwrite", "dry_run", "inputs{base,mechanism,body}",
            "output_bytes", "output_sha256", "output_lines", "output_nodes", "output_frames", "output_triangles"
        });
        ops["merge"] = merge;

        Dictionary<string, object> retarget = new Dictionary<string, object>();
        retarget["description"] = "手臂重定向：把 source（动作源）的手臂世界矩阵旋转增量应用到 skeleton（目标骨架）的手臂骨骼，保持目标骨架的模型与静止姿势，输出目标骨架的动画 SMD。";
        Dictionary<string, object> rp = new Dictionary<string, object>();
        rp["source"] = Param("string", true, null, "动作源 SMD（提供手臂动作）");
        rp["skeleton"] = Param("string", true, null, "目标骨架 SMD（提供骨骼结构与静止姿势）");
        rp["output"] = Param("string", false, null, "输出 SMD 路径；缺省 <source目录>\\<source文件名>_retarget.smd。未以 .smd 结尾时自动补 .smd");
        rp["overwrite"] = Param("boolean", false, false, "输出已存在时是否允许覆盖；默认 false 返回 OUTPUT_EXISTS");
        retarget["parameters"] = rp;
        retarget["result_fields"] = new List<string>(new string[] {
            "operation", "output", "overwrite", "dry_run", "inputs{source,skeleton}",
            "output_bytes", "output_sha256", "output_lines", "output_nodes", "output_frames", "output_triangles"
        });
        ops["retarget"] = retarget;

        Dictionary<string, object> attach = new Dictionary<string, object>();
        attach["description"] = "手臂合并：把 model（手套/袖子网格）的骨骼挂到 skeleton（目标骨架）下；align=true 时按逐骨骼世界矩阵增量把网格对齐到目标姿势。输出包含目标骨架节点 + 手套独有节点，保留 model 的网格。";
        Dictionary<string, object> ap = new Dictionary<string, object>();
        ap["model"] = Param("string", true, null, "手套/袖子模型 SMD（提供网格）");
        ap["skeleton"] = Param("string", true, null, "目标骨架 SMD");
        ap["output"] = Param("string", false, null, "输出 SMD 路径；缺省 <model目录>\\<model文件名>_attach.smd。未以 .smd 结尾时自动补 .smd");
        ap["align"] = Param("boolean", false, true, "是否按逐骨骼世界矩阵把网格对齐到目标骨架姿势；默认 true");
        ap["overwrite"] = Param("boolean", false, false, "输出已存在时是否允许覆盖；默认 false");
        attach["parameters"] = ap;
        attach["result_fields"] = new List<string>(new string[] {
            "operation", "output", "align", "overwrite", "dry_run", "inputs{model,skeleton}",
            "output_bytes", "output_sha256", "output_lines", "output_nodes", "output_frames", "output_triangles"
        });
        ops["attach"] = attach;
        s["operations"] = ops;

        Dictionary<string, object> resultItem = new Dictionary<string, object>();
        resultItem["index"] = "指令在 commands 中的 0 基下标";
        resultItem["id"] = "指令 id";
        resultItem["op"] = "指令名";
        resultItem["ok"] = "该条是否成功";
        resultItem["data"] = "成功时的结果对象";
        resultItem["logs"] = "可选；引擎/校验日志字符串数组（有日志时出现）";
        resultItem["error"] = "失败时为 {code,message}";
        resultItem["skipped"] = "失败后未执行的指令为 true";
        s["result_item"] = resultItem;

        Dictionary<string, object> response = new Dictionary<string, object>();
        response["ok"] = "全部指令成功且无 skipped 时为 true";
        response["protocol"] = Protocol;
        response["protocol_version"] = ProtocolVersion;
        response["tool"] = "{name,version}";
        response["request_id"] = "回显请求的 request_id（可能为 null）";
        response["dry_run"] = "回显请求的 dry_run";
        response["results"] = "按指令顺序排列的结果数组";
        response["summary"] = "{total,succeeded,failed,skipped}";
        response["error"] = "顶层失败时为 {code,message}，否则 null";
        response["elapsed_ms"] = "执行耗时（毫秒）";
        s["response"] = response;

        Dictionary<string, object> errors = new Dictionary<string, object>();
        errors["INVALID_INVOCATION"] = "命令行参数无效（退出码 3）";
        errors["REQUEST_INVALID_JSON"] = "请求不是合法 JSON（退出码 3）";
        errors["REQUEST_INVALID_FORMAT"] = "请求结构或字段类型错误（退出码 3）";
        errors["REQUEST_UNSUPPORTED_VERSION"] = "version 不是 1（退出码 3）";
        errors["REQUEST_TOO_LARGE"] = "请求文件超过 8 MB（退出码 3）";
        errors["REQUEST_READ_ERROR"] = "请求文件不存在或读取失败（退出码 3）";
        errors["REQUEST_INVALID_COMMAND"] = "commands 元素格式错误（退出码 3）";
        errors["REQUEST_DUPLICATE_ID"] = "指令 id 重复（退出码 3）";
        errors["REQUEST_UNKNOWN_OPERATION"] = "op 不在 describe/inspect/merge/retarget/attach 中（退出码 3）";
        errors["INVALID_ARGUMENT"] = "指令参数缺失、类型错误或路径无效（退出码 2）";
        errors["FILE_NOT_FOUND"] = "输入文件不存在（退出码 2）";
        errors["OUTPUT_EXISTS"] = "输出已存在且 overwrite=false（退出码 2）";
        errors["OUTPUT_IS_INPUT"] = "输出路径与某个输入路径相同（退出码 2）";
        errors["OUTPUT_IS_DIRECTORY"] = "输出路径是已存在的目录（退出码 2）";
        errors["OUTPUT_NOT_CREATED"] = "引擎返回成功但未生成输出（退出码 2）";
        errors["ENGINE_FAILED"] = "引擎执行失败（退出码 2，详见 message 与 logs）";
        errors["INVALID_SMD"] = "inspect 目标不是有效 SMD 文本（退出码 2）";
        errors["IO_ERROR"] = "读写失败（退出码 2）";
        errors["SKIPPED"] = "前面指令失败导致本条未执行（退出码 2）";
        errors["INTERNAL_ERROR"] = "未预期的内部错误（退出码 2）";
        errors["COMMAND_FAILED"] = "顶层汇总：有一条或多条指令失败（退出码 2）";
        s["error_codes"] = errors;

        Dictionary<string, object> exits = new Dictionary<string, object>();
        exits["0"] = "全部指令成功";
        exits["2"] = "至少一条指令失败或被 skipped";
        exits["3"] = "请求/协议/调用参数错误（未执行任何写操作）";
        exits["4"] = "接口反射调用失败或内部异常";
        exits["5"] = "响应/schema 文件写入失败";
        s["exit_codes"] = exits;

        s["limits"] = new Dictionary<string, object> {
            { "max_request_bytes", MaxRequestBytes }, { "max_commands", MaxCommands }
        };
        s["notes"] = new List<string>(new string[] {
            "写操作默认 overwrite=false；覆盖必须显式传 true。",
            "output 缺省时按引擎默认规则生成；未以 .smd 结尾自动补 .smd。",
            "路径中可使用环境变量（如 %TEMP%）；相对路径以 working_directory 为基准，命令行参数（请求/响应/ schema）以进程当前目录为基准。",
            "失败时不会留下半成品输出；原有输出文件保持不变。",
            "命令行调用本 exe 的 AI 模式不会再打开图形界面。"
        });
        return s;
    }
}
