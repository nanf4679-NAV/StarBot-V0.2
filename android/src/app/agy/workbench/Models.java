package app.agy.workbench;

import java.text.NumberFormat;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.Date;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.TimeZone;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import org.json.JSONArray;
import org.json.JSONObject;

/**
 * 原生客户端领域模型、后端 JSON 协议解析与业务辅助计算。
 */
final class Models {
    private Models() {}

    static final Map<String, String> MODE_NAMES = new LinkedHashMap<>();
    static final Map<String, String> PHASE_NAMES = new LinkedHashMap<>();
    static final Map<String, String> STATE_NAMES = new LinkedHashMap<>();
    static final Map<String, String> PROVIDER_NAMES = new LinkedHashMap<>();
    static final Map<String, String> STAGE_LABELS = new LinkedHashMap<>();
    static final Set<String> PROCESS_PHASES = new HashSet<>(Arrays.asList(
            "active", "tool_request", "tool_approved", "tool_denied", "tool_running",
            "tool_result", "tool_error", "native_tool", "artifact_action", "verification_pass"
    ));
    static final Set<String> ANSWER_PHASES = new HashSet<>(Arrays.asList(
            "chat", "work", "group", "finish", "verify", "handoff", "revision",
            "error", "verification_required", "verification_skipped"
    ));
    private static final Pattern MENTION_AT_START = Pattern.compile("^@([a-z0-9_-]+)", Pattern.CASE_INSENSITIVE);
    private static final Pattern MENTION_ANY = Pattern.compile("(?<![\\w@])@([a-z][a-z0-9_-]{0,23})\\b", Pattern.CASE_INSENSITIVE);

    static {
        MODE_NAMES.put("chat", "对话");
        MODE_NAMES.put("dispatch", "派单");
        MODE_NAMES.put("group", "群聊");
        MODE_NAMES.put("swarm", "Swarm");
        MODE_NAMES.put("machine", "本机操作");

        PHASE_NAMES.put("task", "消息");
        PHASE_NAMES.put("assign", "派单");
        PHASE_NAMES.put("chat", "回复");
        PHASE_NAMES.put("group", "发言");
        PHASE_NAMES.put("work", "交付");
        PHASE_NAMES.put("finish", "汇总");
        PHASE_NAMES.put("handoff", "交接");
        PHASE_NAMES.put("verify", "验收");
        PHASE_NAMES.put("error", "失败");
        PHASE_NAMES.put("tool_request", "工具申请");
        PHASE_NAMES.put("tool_approved", "已批准");
        PHASE_NAMES.put("tool_denied", "已拒绝");
        PHASE_NAMES.put("tool_running", "执行工具");
        PHASE_NAMES.put("tool_result", "本机输出");
        PHASE_NAMES.put("tool_error", "工具错误");
        PHASE_NAMES.put("artifact_action", "交付文件");
        PHASE_NAMES.put("native_tool", "原生工具");
        PHASE_NAMES.put("revision_requested", "要求返工");
        PHASE_NAMES.put("revision", "修订");
        PHASE_NAMES.put("verification_pass", "验收通过");
        PHASE_NAMES.put("waiting_pc", "等待电脑上线");
        PHASE_NAMES.put("active", "执行中");

        STATE_NAMES.put("running", "进行中");
        STATE_NAMES.put("waiting_pc", "等待电脑上线");
        STATE_NAMES.put("done", "已完成");
        STATE_NAMES.put("partial", "部分完成");
        STATE_NAMES.put("failed", "失败");

        PROVIDER_NAMES.put("demo", "演示");
        PROVIDER_NAMES.put("acp", "Antigravity ACP");
        PROVIDER_NAMES.put("ollama", "Ollama");
        PROVIDER_NAMES.put("lmstudio", "LM Studio");
        PROVIDER_NAMES.put("bundled", "本机");
        PROVIDER_NAMES.put("llamacpp", "llama.cpp");
        PROVIDER_NAMES.put("codex", "Codex App Server");
        PROVIDER_NAMES.put("grok", "Grok API");
        PROVIDER_NAMES.put("openai", "兼容 API");
        PROVIDER_NAMES.put("opencode", "OpenCode Go");

        STAGE_LABELS.put("conversation", "正在回复");
        STAGE_LABELS.put("plan", "拆解并分配任务");
        STAGE_LABELS.put("chat", "准备回复");
        STAGE_LABELS.put("work", "执行分配的任务");
        STAGE_LABELS.put("group", "准备发言");
        STAGE_LABELS.put("verify", "检查交付结果");
        STAGE_LABELS.put("handoff", "处理协作交接");
        STAGE_LABELS.put("revision", "按反馈修订");
        STAGE_LABELS.put("finish", "汇总结果");
        STAGE_LABELS.put("machine", "决定所需的本机操作");
    }

    static final class RoleItem {
        final String id;
        final String name;
        final String description;
        final String avatar;
        String provider;
        String model;
        Object thinking; // null, Boolean, or String
        String executionTarget;
        final List<String> tools;

        RoleItem(String id, String name, String description, String avatar,
                 String provider, String model, Object thinking, String executionTarget, List<String> tools) {
            this.id = id;
            this.name = name;
            this.description = description;
            this.avatar = avatar;
            this.provider = provider;
            this.model = model;
            this.thinking = thinking;
            this.executionTarget = executionTarget;
            this.tools = tools;
        }

        static RoleItem fromJson(JSONObject obj) {
            String id = obj.optString("id", "");
            String name = obj.optString("name", id);
            String desc = obj.optString("description", "");
            String avatar = obj.isNull("avatar") ? "" : obj.optString("avatar", "");
            String provider = obj.optString("provider", "");
            String model = obj.isNull("model") ? "" : obj.optString("model", "");
            Object thinking = parseThinking(obj.opt("thinking"));
            String execTarget = obj.optString("execution_target", "desktop");
            List<String> tools = new ArrayList<>();
            JSONArray tArr = obj.optJSONArray("tools");
            if (tArr != null) {
                for (int i = 0; i < tArr.length(); i++) {
                    String t = tArr.optString(i, "");
                    if (!t.isEmpty()) tools.add(t);
                }
            }
            return new RoleItem(id, name, desc, avatar, provider, model, thinking, execTarget, tools);
        }
    }

    static Object parseThinking(Object raw) {
        if (raw == null || raw == JSONObject.NULL) return null;
        if (raw instanceof Boolean) return raw;
        String s = String.valueOf(raw).trim();
        if (s.isEmpty() || "null".equalsIgnoreCase(s)) return null;
        if ("true".equalsIgnoreCase(s)) return Boolean.TRUE;
        if ("false".equalsIgnoreCase(s)) return Boolean.FALSE;
        return s;
    }

    static String thinkingLabel(Object level) {
        if (level == null) return "跟随模型";
        if (Boolean.FALSE.equals(level)) return "关闭";
        if (Boolean.TRUE.equals(level)) return "开启";
        String s = String.valueOf(level);
        switch (s) {
            case "low": return "低";
            case "medium": return "中";
            case "high": return "高";
            case "xhigh": return "超高";
            case "max": return "最大";
            case "ultra": return "极高";
            case "minimal": return "最低";
            case "none": return "关闭";
            default: return s;
        }
    }

    static String formatRoute(RoleItem role) {
        if (role == null) return "";
        List<String> parts = new ArrayList<>();
        if (role.provider != null && !role.provider.isEmpty()) {
            String pn = PROVIDER_NAMES.containsKey(role.provider) ? PROVIDER_NAMES.get(role.provider) : role.provider;
            parts.add(pn);
        }
        if (role.model != null && !role.model.isEmpty()) {
            parts.add(role.model);
        }
        if (role.thinking != null) {
            String tl = thinkingLabel(role.thinking);
            if (!tl.isEmpty() && !"跟随模型".equals(tl)) parts.add(tl);
        }
        return join(" · ", parts);
    }

    static final class GroupItem {
        final String id;
        final String name;
        final List<String> members;

        GroupItem(String id, String name, List<String> members) {
            this.id = id;
            this.name = name;
            this.members = members;
        }

        static GroupItem fromJson(JSONObject obj) {
            String id = obj.optString("id", "");
            String name = obj.optString("name", "群聊");
            List<String> m = new ArrayList<>();
            JSONArray arr = obj.optJSONArray("members");
            if (arr != null) {
                for (int i = 0; i < arr.length(); i++) {
                    String rid = arr.optString(i, "");
                    if (!rid.isEmpty()) m.add(rid);
                }
            }
            return new GroupItem(id, name, m);
        }
    }

    static final class SessionItem {
        final String id;
        final String title;
        final boolean localOnly;
        final boolean hasMessages;

        SessionItem(String id, String title, boolean localOnly, boolean hasMessages) {
            this.id = id;
            this.title = title;
            this.localOnly = localOnly;
            this.hasMessages = hasMessages;
        }

        static SessionItem fromJson(JSONObject obj) {
            return new SessionItem(
                    obj.optString("id", "main"),
                    obj.optString("title", "默认对话"),
                    obj.optBoolean("local_only", false),
                    obj.optBoolean("has_messages", false)
            );
        }
    }

    static final class HostState {
        final String connectedVia;
        final boolean pcOnline;
        final boolean standbyActive;
        final String activeHostLabel;
        final boolean relayConnected;
        final String serverProvider;
        final String serverProviderName;
        final String serverEndpoint;
        final String serverModel;
        final boolean serverKeyConfigured;
        final boolean serverReady;
        final JSONObject relayFallback;
        final boolean takeoverRequested;
        final String takeoverReason;

        HostState(String connectedVia, boolean pcOnline, boolean standbyActive, String activeHostLabel,
                  boolean relayConnected, String serverProvider, String serverProviderName,
                  String serverEndpoint, String serverModel, boolean serverKeyConfigured,
                  boolean serverReady, JSONObject relayFallback,
                  boolean takeoverRequested, String takeoverReason) {
            this.connectedVia = connectedVia;
            this.pcOnline = pcOnline;
            this.standbyActive = standbyActive;
            this.activeHostLabel = activeHostLabel;
            this.relayConnected = relayConnected;
            this.serverProvider = serverProvider;
            this.serverProviderName = serverProviderName;
            this.serverEndpoint = serverEndpoint;
            this.serverModel = serverModel;
            this.serverKeyConfigured = serverKeyConfigured;
            this.serverReady = serverReady;
            this.relayFallback = relayFallback;
            this.takeoverRequested = takeoverRequested;
            this.takeoverReason = takeoverReason;
        }

        static HostState fromJson(JSONObject obj) {
            if (obj == null) return null;
            JSONObject srv = obj.optJSONObject("server_model");
            JSONObject tk = obj.optJSONObject("takeover");
            return new HostState(
                    obj.optString("connected_via", "desktop_lan"),
                    obj.optBoolean("pc_online", true),
                    obj.optBoolean("standby_active", false),
                    obj.optString("active_host_label", ""),
                    obj.optBoolean("relay_connected", false),
                    srv != null ? srv.optString("provider", "deepseek") : "",
                    srv != null ? srv.optString("provider_name", "国产模型") : "国产模型",
                    srv != null ? srv.optString("endpoint", "") : "",
                    srv != null ? srv.optString("model", "") : "",
                    srv != null && srv.optBoolean("key_configured", false),
                    srv != null && srv.optBoolean("ready", false),
                    obj.optJSONObject("relay_fallback"),
                    tk != null && tk.optBoolean("requested_by_bot", false),
                    tk != null ? tk.optString("reason", "") : ""
            );
        }
    }

    static final class EventItem {
        final int seq;
        final String role;
        final String phase;
        final String text;
        final String time;

        EventItem(int seq, String role, String phase, String text, String time) {
            this.seq = seq;
            this.role = role;
            this.phase = phase;
            this.text = text;
            this.time = time;
        }

        static EventItem fromJson(JSONObject obj) {
            return new EventItem(
                    obj.optInt("seq", 0),
                    obj.optString("role", ""),
                    obj.optString("phase", ""),
                    obj.optString("text", ""),
                    obj.optString("time", "")
            );
        }
    }

    static final class ApprovalItem {
        final String id;
        final String role;
        final String label;
        final String target;
        final String op;
        final boolean overwrite;
        final String detail;

        ApprovalItem(String id, String role, String label, String target, String op, boolean overwrite, String detail) {
            this.id = id;
            this.role = role;
            this.label = label;
            this.target = target;
            this.op = op;
            this.overwrite = overwrite;
            this.detail = detail;
        }

        static ApprovalItem fromJson(JSONObject obj) {
            if (obj == null) return null;
            String id = obj.optString("id", "");
            if (id.isEmpty()) return null;
            JSONObject tool = obj.optJSONObject("tool");
            String op = tool != null ? tool.optString("op", "") : "";
            boolean overwrite = tool != null && tool.optBoolean("overwrite", false);
            String detail = "";
            if (tool != null) {
                if (!tool.isNull("script") && tool.has("script")) detail = tool.optString("script", "");
                else if (!tool.isNull("text") && tool.has("text")) detail = tool.optString("text", "");
            }
            return new ApprovalItem(
                    id,
                    obj.optString("role", ""),
                    obj.optString("label", "本机操作"),
                    obj.optString("target", ""),
                    op,
                    overwrite,
                    detail
            );
        }
    }

    static final class AttachmentItem {
        final String id;
        final String name;
        final String kind;
        final String mime;
        final String sizeLabel;
        final String note;

        AttachmentItem(String id, String name, String kind, String mime, String sizeLabel, String note) {
            this.id = id;
            this.name = name;
            this.kind = kind;
            this.mime = mime;
            this.sizeLabel = sizeLabel;
            this.note = note;
        }

        static AttachmentItem fromJson(JSONObject obj) {
            return new AttachmentItem(
                    obj.optString("id", ""),
                    obj.optString("name", "附件"),
                    obj.optString("kind", "text"),
                    obj.optString("mime", ""),
                    obj.optString("size_label", ""),
                    obj.optString("note", "")
            );
        }
    }

    static final class LiveItem {
        final String role;
        final String kind;
        final String text;

        LiveItem(String role, String kind, String text) {
            this.role = role;
            this.kind = kind;
            this.text = text;
        }

        static LiveItem fromJson(JSONObject obj) {
            return new LiveItem(
                    obj.optString("role", ""),
                    obj.optString("kind", "reply"),
                    obj.optString("text", "")
            );
        }
    }

    static final class MetricVal {
        final long value;
        final boolean partial;

        MetricVal(long value, boolean partial) {
            this.value = value;
            this.partial = partial;
        }
    }

    static final class UsageInfo {
        final int calls;
        final Double hitRate;
        final Map<String, MetricVal> metrics;
        final List<String[]> roleModels; // [roleId, modelName]

        UsageInfo(int calls, Double hitRate, Map<String, MetricVal> metrics, List<String[]> roleModels) {
            this.calls = calls;
            this.hitRate = hitRate;
            this.metrics = metrics;
            this.roleModels = roleModels;
        }

        static UsageInfo fromJson(JSONObject obj) {
            if (obj == null) return null;
            int calls = obj.optInt("calls", 0);
            Double hit = null;
            if (!obj.isNull("hit_rate") && obj.has("hit_rate")) {
                double d = obj.optDouble("hit_rate", Double.NaN);
                if (!Double.isNaN(d) && !Double.isInfinite(d)) hit = d;
            }
            Map<String, MetricVal> metrics = new LinkedHashMap<>();
            JSONObject mObj = obj.optJSONObject("metrics");
            if (mObj != null) {
                Iterator<String> keys = mObj.keys();
                while (keys.hasNext()) {
                    String k = keys.next();
                    JSONObject item = mObj.optJSONObject(k);
                    if (item != null && item.has("value") && !item.isNull("value")) {
                        metrics.put(k, new MetricVal(item.optLong("value", 0L), item.optBoolean("partial", false)));
                    }
                }
            }
            List<String[]> rm = new ArrayList<>();
            JSONArray mArr = obj.optJSONArray("models");
            if (mArr != null) {
                for (int i = 0; i < mArr.length(); i++) {
                    JSONObject entry = mArr.optJSONObject(i);
                    if (entry != null) {
                        String r = entry.optString("role", "");
                        String m = entry.optString("model", "");
                        if (!m.isEmpty()) rm.add(new String[]{r, m});
                    }
                }
            }
            return new UsageInfo(calls, hit, metrics, rm);
        }
    }

    static final class RunData {
        final String id;
        final String mode;
        final String prompt;
        final String previous;
        final String status;
        final String created;
        final String room;
        final String session;
        final int epoch;
        final String runtime;
        final boolean local;
        final boolean cloudTools;
        final List<String> roles;
        final String result;
        final String error;
        final String executionHost;
        final String executionLabel;
        final String originHost;
        final String lastSender;
        final String lastMessage;
        final String snippet;
        final boolean awaitingApproval;
        final List<EventItem> events;
        final List<AttachmentItem> attachments;
        final List<String> artifacts;
        final List<LiveItem> live;
        final ApprovalItem approval;
        final UsageInfo usage;
        final String rawSignature;

        RunData(JSONObject obj) {
            this.id = obj.optString("id", "");
            this.mode = obj.optString("mode", "chat");
            this.prompt = obj.optString("prompt", "");
            this.previous = obj.isNull("previous") ? "" : obj.optString("previous", "");
            this.status = obj.optString("status", "done");
            this.created = obj.optString("created", "");
            this.room = obj.isNull("room") ? "" : obj.optString("room", "");
            this.session = obj.optString("session", "main");
            this.epoch = obj.optInt("epoch", 0);
            this.runtime = obj.optString("runtime", "configured");
            this.local = obj.optBoolean("local", false);
            this.cloudTools = obj.optBoolean("cloud_tools", false);

            this.roles = new ArrayList<>();
            JSONArray rArr = obj.optJSONArray("roles");
            if (rArr != null) {
                for (int i = 0; i < rArr.length(); i++) {
                    String rid = rArr.optString(i, "");
                    if (!rid.isEmpty()) this.roles.add(rid);
                }
            }

            this.result = obj.isNull("result") ? "" : obj.optString("result", "");
            this.error = obj.isNull("error") ? "" : obj.optString("error", "");
            this.executionHost = obj.isNull("execution_host") ? "" : obj.optString("execution_host", "");
            this.executionLabel = obj.isNull("execution_label") ? "" : obj.optString("execution_label", "");
            this.originHost = obj.isNull("origin_host") ? "" : obj.optString("origin_host", "");
            this.lastSender = obj.isNull("last_sender") ? "" : obj.optString("last_sender", "");
            this.lastMessage = obj.isNull("last_message") ? "" : obj.optString("last_message", "");
            this.snippet = obj.isNull("snippet") ? "" : obj.optString("snippet", "");
            this.approval = ApprovalItem.fromJson(obj.optJSONObject("approval"));
            this.awaitingApproval = obj.optBoolean("awaiting_approval", false) || this.approval != null;

            this.events = new ArrayList<>();
            JSONArray evArr = obj.optJSONArray("events");
            if (evArr != null) {
                for (int i = 0; i < evArr.length(); i++) {
                    JSONObject ev = evArr.optJSONObject(i);
                    if (ev != null) this.events.add(EventItem.fromJson(ev));
                }
            }

            this.attachments = new ArrayList<>();
            JSONArray attArr = obj.optJSONArray("attachments");
            if (attArr != null) {
                for (int i = 0; i < attArr.length(); i++) {
                    JSONObject att = attArr.optJSONObject(i);
                    if (att != null) this.attachments.add(AttachmentItem.fromJson(att));
                }
            }

            this.artifacts = new ArrayList<>();
            JSONArray artArr = obj.optJSONArray("artifacts");
            if (artArr != null) {
                for (int i = 0; i < artArr.length(); i++) {
                    String name = artArr.optString(i, "");
                    if (!name.isEmpty()) this.artifacts.add(name);
                }
            }

            this.live = new ArrayList<>();
            JSONArray liveArr = obj.optJSONArray("live");
            if (liveArr != null) {
                for (int i = 0; i < liveArr.length(); i++) {
                    JSONObject lv = liveArr.optJSONObject(i);
                    if (lv != null) this.live.add(LiveItem.fromJson(lv));
                }
            }

            this.usage = UsageInfo.fromJson(obj.optJSONObject("usage"));
            int lastSeq = this.events.isEmpty() ? -1 : this.events.get(this.events.size() - 1).seq;
            String appId = this.approval != null ? this.approval.id : "";
            String liveSig = this.live.isEmpty() ? "" : (this.live.size() + ":" + this.live.get(this.live.size() - 1).text.length());
            this.rawSignature = this.id + "|" + this.status + "|" + lastSeq + "|" + this.executionHost
                    + "|" + this.executionLabel + "|" + appId + "|" + this.artifacts.size()
                    + "|" + this.attachments.size()
                    + "|" + this.error + "|" + this.result.length() + "|" + liveSig
                    + "|" + (this.usage != null ? this.usage.calls : 0);
        }

        List<EventItem> normalizedEvents() {
            boolean hasUser = false;
            for (EventItem e : events) {
                if ("user".equals(e.role)) {
                    hasUser = true;
                    break;
                }
            }
            if (hasUser) return events;
            List<EventItem> out = new ArrayList<>(events.size() + 1);
            out.add(new EventItem(0, "user", "task", prompt, created));
            out.addAll(events);
            return out;
        }

        boolean isDelegated() {
            if ("dispatch".equals(mode) || "swarm".equals(mode)) return true;
            for (EventItem e : events) {
                if ("assign".equals(e.phase) || "work".equals(e.phase) || "handoff".equals(e.phase)
                        || "verify".equals(e.phase) || "revision".equals(e.phase)
                        || "revision_requested".equals(e.phase) || "finish".equals(e.phase)) {
                    return true;
                }
            }
            return false;
        }
    }

    static final class BadgeSpec {
        final String hostKind; // "waiting_pc", "server", "desktop"
        final String label;

        BadgeSpec(String hostKind, String label) {
            this.hostKind = hostKind;
            this.label = label;
        }
    }

    static BadgeSpec executionBadge(RunData run, String roleId) {
        if (run == null) return null;
        if ("waiting_pc".equals(run.status)) {
            return new BadgeSpec("waiting_pc", "⏳ 等待电脑上线");
        }
        String host = !run.executionHost.isEmpty()
                ? run.executionHost
                : ("server".equals(run.originHost) ? "server" : "desktop");
        String prefix = "server".equals(host) ? "☁ 云端服务器" : "💻 本机电脑";
        String modelName = "";
        if (roleId != null && !roleId.isEmpty() && run.usage != null) {
            for (String[] pair : run.usage.roleModels) {
                if (roleId.equals(pair[0]) && !pair[1].isEmpty()) {
                    modelName = pair[1];
                    break;
                }
            }
        }
        if (modelName.isEmpty() && roleId != null && !roleId.isEmpty()) {
            for (int i = run.events.size() - 1; i >= 0; i--) {
                EventItem ev = run.events.get(i);
                if ("active".equals(ev.phase) && roleId.equals(ev.role) && !ev.text.isEmpty()) {
                    String[] parts = ev.text.split(" · ");
                    List<String> clean = new ArrayList<>();
                    for (int j = 1; j < parts.length; j++) {
                        String p = parts[j].trim();
                        if (!p.isEmpty() && !"本机电脑".equals(p) && !"云端服务器".equals(p)) {
                            clean.add(p);
                            if (clean.size() >= 2) break;
                        }
                    }
                    modelName = join(" · ", clean);
                    break;
                }
            }
        }
        if (modelName.isEmpty() && !run.executionLabel.isEmpty()) {
            modelName = run.executionLabel.replaceFirst("^(本机电脑|云端服务器)\\s*·?\\s*", "").trim();
        }
        String text = modelName.isEmpty() ? prefix : (prefix + " · " + modelName);
        return new BadgeSpec(host, text);
    }

    /**
     * 完整合并专员 work / revision 交付正文与总管 result 小结。
     */
    static String deliverableText(RunData run, Map<String, RoleItem> roleMap) {
        if (run == null) return "";
        if (!"machine".equals(run.mode) && !run.events.isEmpty()) {
            Map<String, String> latestByRole = new LinkedHashMap<>();
            for (EventItem e : run.events) {
                if (("work".equals(e.phase) || "revision".equals(e.phase)) && e.text != null && !e.text.trim().isEmpty()) {
                    latestByRole.put(e.role, e.text.trim());
                }
            }
            if (!latestByRole.isEmpty()) {
                List<String> sections = new ArrayList<>();
                boolean multi = latestByRole.size() > 1;
                for (Map.Entry<String, String> entry : latestByRole.entrySet()) {
                    String rid = entry.getKey();
                    RoleItem r = roleMap != null ? roleMap.get(rid) : null;
                    String rName = r != null ? r.name : rid;
                    if (multi) {
                        sections.add("### " + rName + " · 交付\n\n" + entry.getValue());
                    } else {
                        sections.add(entry.getValue());
                    }
                }
                String body = join("\n\n", sections);
                String trimmedRes = run.result != null ? run.result.trim() : "";
                if (!trimmedRes.isEmpty() && !body.contains(trimmedRes)) {
                    return body + "\n\n### 总管小结\n\n" + trimmedRes;
                }
                return body;
            }
        }
        return run.result != null ? run.result : "";
    }

    static final class TrackerStep {
        final String roleId;
        final String stateLabel;

        TrackerStep(String roleId, String stateLabel) {
            this.roleId = roleId;
            this.stateLabel = stateLabel;
        }
    }

    static List<TrackerStep> buildTrackerSteps(RunData run, List<EventItem> events) {
        List<String> order = new ArrayList<>();
        Map<String, String> stateMap = new HashMap<>();
        for (EventItem ev : events) {
            if ("assign".equals(ev.phase)) {
                touchStep(order, stateMap, ev.role, "已派单");
                Matcher m = MENTION_AT_START.matcher(ev.text != null ? ev.text.trim() : "");
                if (m.find()) {
                    String assignee = m.group(1).toLowerCase(Locale.ROOT);
                    if (!stateMap.containsKey(assignee)) {
                        touchStep(order, stateMap, assignee, "running".equals(run.status) ? "准备接手" : "已接单");
                    }
                }
            } else if ("active".equals(ev.phase)) {
                touchStep(order, stateMap, ev.role, "处理中");
            } else if ("tool_request".equals(ev.phase)) {
                touchStep(order, stateMap, ev.role, "等待批准");
            } else if ("tool_running".equals(ev.phase) || "native_tool".equals(ev.phase)) {
                touchStep(order, stateMap, ev.role, "执行工具");
            } else if ("work".equals(ev.phase) || "revision".equals(ev.phase)) {
                touchStep(order, stateMap, ev.role, "已交付");
            } else if ("handoff".equals(ev.phase)) {
                touchStep(order, stateMap, ev.role, "已交接");
            } else if ("verify".equals(ev.phase) || "verification_pass".equals(ev.phase)) {
                touchStep(order, stateMap, ev.role, "已核验");
            } else if ("revision_requested".equals(ev.phase)) {
                touchStep(order, stateMap, ev.role, "要求修订");
            } else if ("finish".equals(ev.phase)) {
                touchStep(order, stateMap, ev.role, "已汇总");
            } else if ("verification_required".equals(ev.phase) || "verification_skipped".equals(ev.phase)) {
                touchStep(order, stateMap, ev.role, "待验证账号");
            } else if ("error".equals(ev.phase)) {
                touchStep(order, stateMap, ev.role, "执行受阻");
            }
        }
        if (order.isEmpty() && !run.roles.isEmpty()) {
            String fallback = "running".equals(run.status)
                    ? "处理中"
                    : (STATE_NAMES.containsKey(run.status) ? STATE_NAMES.get(run.status) : "已参与");
            for (String rid : run.roles) {
                touchStep(order, stateMap, rid, fallback);
            }
        }
        List<TrackerStep> res = new ArrayList<>();
        for (String rid : order) {
            res.add(new TrackerStep(rid, stateMap.get(rid)));
        }
        return res;
    }

    private static void touchStep(List<String> order, Map<String, String> map, String roleId, String label) {
        if (roleId == null || roleId.isEmpty() || "user".equals(roleId)) return;
        if (!map.containsKey(roleId)) order.add(roleId);
        map.put(roleId, label);
    }

    static final class ActiveStep {
        final String roleId;
        final String label;
        final String note;
        final boolean waiting;

        ActiveStep(String roleId, String label, String note, boolean waiting) {
            this.roleId = roleId;
            this.label = label;
            this.note = note;
            this.waiting = waiting;
        }
    }

    static List<ActiveStep> computeActiveSteps(RunData run, String decidedApprovalId) {
        Map<String, ActiveStep> map = new LinkedHashMap<>();
        if (run != null) {
            for (EventItem ev : run.events) {
                String id = ev.role;
                if ("active".equals(ev.phase)) {
                    String[] parts = (ev.text != null ? ev.text : "").split(" · ");
                    String stepKey = parts.length > 0 ? parts[0] : "";
                    String label = STAGE_LABELS.containsKey(stepKey) ? STAGE_LABELS.get(stepKey) : "正在处理";
                    List<String> rest = new ArrayList<>();
                    for (int i = 1; i < parts.length; i++) rest.add(parts[i]);
                    map.put(id, new ActiveStep(id, label, join(" · ", rest), false));
                } else if ("assign".equals(ev.phase)) {
                    map.remove(id);
                    Matcher m = MENTION_AT_START.matcher(ev.text != null ? ev.text.trim() : "");
                    if (m.find()) {
                        String assignee = m.group(1).toLowerCase(Locale.ROOT);
                        if (!map.containsKey(assignee)) {
                            map.put(assignee, new ActiveStep(assignee, "已派单，准备开始", "", false));
                        }
                    }
                } else if ("native_tool".equals(ev.phase)) {
                    map.put(id, new ActiveStep(id, ev.text, "", false));
                } else if ("tool_running".equals(ev.phase)) {
                    map.put(id, new ActiveStep(id, "正在执行 · " + ev.text, "", false));
                } else if ("tool_result".equals(ev.phase)) {
                    map.put(id, new ActiveStep(id, "工具已返回，整理结果", "", false));
                } else if (ANSWER_PHASES.contains(ev.phase)) {
                    map.remove(id);
                }
            }
            if (run.approval != null && !run.approval.id.equals(decidedApprovalId)) {
                String r = run.approval.role.isEmpty() ? "user" : run.approval.role;
                map.put(r, new ActiveStep(r, run.approval.label, run.approval.target, true));
            }
        }
        return new ArrayList<>(map.values());
    }

    static String findPreviousTurn(List<RunData> conversationRuns, String mode, String room,
                                   String session, int epoch, String runtime, boolean local,
                                   boolean allowCloudTools, String roleId, String prompt,
                                   GroupItem activeGroup, Map<String, RoleItem> roleMap) {
        if (!"chat".equals(mode) && !"group".equals(mode)) return null;
        List<String> participants;
        if (activeGroup != null) {
            List<String> mentioned = new ArrayList<>();
            Matcher m = MENTION_ANY.matcher(prompt != null ? prompt : "");
            while (m.find()) {
                String cand = m.group(1).toLowerCase(Locale.ROOT);
                if (roleMap.containsKey(cand) && !mentioned.contains(cand)) {
                    mentioned.add(cand);
                }
            }
            participants = !mentioned.isEmpty() ? mentioned : activeGroup.members;
        } else {
            participants = Collections.singletonList(roleId);
        }
        String partSig = join(":", participants);
        for (int i = conversationRuns.size() - 1; i >= 0; i--) {
            RunData run = conversationRuns.get(i);
            boolean statusOk = "done".equals(run.status)
                    || ("group".equals(run.mode) && "partial".equals(run.status) && !run.result.isEmpty());
            if (!statusOk) continue;
            boolean modeOk = mode.equals(run.mode)
                    || ("role:lead".equals(room) && ("dispatch".equals(run.mode) || "swarm".equals(run.mode)));
            if (!modeOk) continue;
            if (!session.equals(run.session) || epoch != run.epoch) continue;
            if (!runtime.equals(run.runtime) || local != run.local) continue;
            if (run.cloudTools && !allowCloudTools) continue;
            if (activeGroup != null || "role:lead".equals(room) || join(":", run.roles).equals(partSig)) {
                return run.id;
            }
        }
        return null;
    }

    static String displayTime(String iso) {
        if (iso == null || iso.isEmpty()) return "";
        // 快速提取 ISO-8601 时间字符串并转为本地 HH:mm
        try {
            String clean = iso.trim();
            if (clean.endsWith("Z")) {
                String base = clean.substring(0, clean.length() - 1);
                int dot = base.indexOf('.');
                if (dot > 0) base = base.substring(0, dot);
                SimpleDateFormat parser = new SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss", Locale.US);
                parser.setTimeZone(TimeZone.getTimeZone("UTC"));
                Date d = parser.parse(base);
                if (d != null) {
                    SimpleDateFormat out = new SimpleDateFormat("HH:mm", Locale.CHINA);
                    return out.format(d);
                }
            }
            int tIdx = clean.indexOf('T');
            if (tIdx > 0 && clean.length() >= tIdx + 6) {
                return clean.substring(tIdx + 1, tIdx + 6);
            }
        } catch (Exception ignored) {
        }
        return "";
    }

    static long parseIsoMillis(String iso) {
        if (iso == null || iso.isEmpty()) return 0L;
        try {
            String clean = iso.trim();
            if (clean.endsWith("Z")) {
                String base = clean.substring(0, clean.length() - 1);
                int dot = base.indexOf('.');
                if (dot > 0) base = base.substring(0, dot);
                SimpleDateFormat parser = new SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss", Locale.US);
                parser.setTimeZone(TimeZone.getTimeZone("UTC"));
                Date d = parser.parse(base);
                if (d != null) return d.getTime();
            }
        } catch (Exception ignored) {
        }
        return 0L;
    }

    static String formatNumber(long val) {
        return NumberFormat.getIntegerInstance(Locale.CHINA).format(val);
    }

    static String join(String sep, List<String> items) {
        if (items == null || items.isEmpty()) return "";
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < items.size(); i++) {
            if (i > 0) sb.append(sep);
            sb.append(items.get(i));
        }
        return sb.toString();
    }
}
