using Lemonkuma.Prober.Persistence;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;

namespace Lemonkuma.Prober.Authorization.Server;

/// <summary>Minimal server-rendered consent and device pages; the console in #12 can replace the look later.</summary>
public static class OAuthPages
{
    private static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    private static readonly Dictionary<string, (string Label, string Description)> ScopeCopy = new()
    {
        [ScopeWire.ProfileRead] = ("读取资料", "公开的玩家资料"),
        [ScopeWire.RecordsRead] = ("读取成绩", "全部成绩与牌子进度"),
        [ScopeWire.RecordsWrite] = ("写入成绩", "导入成绩、修改记录"),
        [ScopeWire.SyncTrigger] = ("触发同步", "让 Lemonkuma 登录你的水鱼/落雪账号同步"),
    };

    private static readonly (string Key, string Label, string[] Scopes)[] Presets =
    [
        ("readonly", "只读成绩的 bot", [ScopeWire.ProfileRead, ScopeWire.RecordsRead]),
        ("sync", "需要同步的工具", [ScopeWire.ProfileRead, ScopeWire.RecordsRead, ScopeWire.SyncTrigger]),
        ("full", "完全访问", ScopeWire.All),
    ];

    public static string Consent(AuthorizeRequest request)
    {
        StringBuilder body = new();
        body.Append("<h1>").Append(Encoder.Encode(request.App.Name)).Append("</h1>");

        if (!string.IsNullOrEmpty(request.App.Description))
        {
            body.Append("<p class=\"muted\">").Append(Encoder.Encode(request.App.Description)).Append("</p>");
        }

        body.Append("<p>以 <strong>").Append(Encoder.Encode(request.User.DisplayName ?? request.User.Id.ToString()))
            .Append("</strong> 的身份授权。</p>");

        body.Append("<form method=\"post\">");
        body.Append(Hidden("response_type", AuthorizeService.ResponseType));
        body.Append(Hidden("client_id", request.App.ClientId));
        body.Append(Hidden("redirect_uri", request.RedirectUri));
        body.Append(Hidden("state", request.State));
        body.Append(Hidden("code_challenge", request.CodeChallenge));
        body.Append(Hidden("nonce", request.Nonce));
        body.Append(Hidden("scope", request.Scope));
        body.Append(Hidden("preset", ""));

        body.Append("<fieldset><legend>预设</legend>");
        foreach ((string key, string label, string[] scopes) in Presets)
        {
            if (scopes.All(x => request.Scope.Split(' ').Contains(x)))
            {
                body.Append("<label class=\"inline\"><input type=\"radio\" name=\"preset_choice\" value=\"")
                    .Append(key).Append("\"> ").Append(Encoder.Encode(label)).Append("</label><br>");
            }
        }

        body.Append("</fieldset><fieldset><legend>权限</legend>");
        foreach (string scope in request.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            (string label, string description) = ScopeCopy.GetValueOrDefault(scope, (scope, ""));
            body.Append("<label class=\"block\"><input type=\"checkbox\" name=\"granted\" value=\"")
                .Append(Encoder.Encode(scope)).Append("\" checked> ")
                .Append(Encoder.Encode(label)).Append(" <span class=\"muted\">")
                .Append(Encoder.Encode(description)).Append("</span>");
            if (scope == ScopeWire.SyncTrigger)
            {
                body.Append(" <em>会操作你的上游账号</em>");
            }

            body.Append("</label>");
        }

        body.Append("</fieldset><fieldset><legend>应用侧用户标识（可选）</legend>")
            .Append("<label class=\"block\">外部 ID <input name=\"external_id\" maxlength=\"128\">")
            .Append("<span class=\"muted\">用于 on-behalf-of 的 ref: 主体，只保存其哈希</span></label>")
            .Append("<label class=\"block\">展示名 <input name=\"binding_label\" maxlength=\"64\">")
            .Append("<span class=\"muted\">仅用于界面展示</span></label></fieldset>");

        body.Append("<div class=\"actions\"><button name=\"decision\" value=\"approve\">同意</button>")
            .Append("<button name=\"decision\" value=\"deny\" formnovalidate>拒绝</button></div></form>");

        // Presets tick the matching boxes without a build step.
        body.Append("<script>const presets=")
            .Append(System.Text.Json.JsonSerializer.Serialize(Presets.ToDictionary(x => x.Key, x => x.Scopes)))
            .Append(";document.querySelectorAll('input[name=preset_choice]').forEach(r=>r.addEventListener('change',()=>{")
            .Append("document.querySelectorAll('input[name=granted]').forEach(b=>b.checked=presets[r.value].includes(b.value));}));")
            .Append("</script>");
        return Layout("授权", body.ToString());
    }

    public static string Device(string userCode, string? scope, string? appName, string? error = null)
    {
        StringBuilder body = new();
        body.Append("<h1>设备授权</h1>");
        if (!string.IsNullOrEmpty(error))
        {
            body.Append("<p class=\"error\">").Append(Encoder.Encode(error)).Append("</p>");
        }

        body.Append("<form method=\"post\">")
            .Append("<label class=\"block\">验证码 <input name=\"user_code\" value=\"")
            .Append(Encoder.Encode(userCode)).Append("\" required></label>");
        if (!string.IsNullOrEmpty(appName))
        {
            body.Append("<p>").Append(Encoder.Encode(appName)).Append(" 请求：</p>");
        }

        foreach (string item in (scope ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            (string label, _) = ScopeCopy.GetValueOrDefault(item, (item, ""));
            body.Append("<label class=\"block\"><input type=\"checkbox\" name=\"granted\" value=\"")
                .Append(Encoder.Encode(item)).Append("\" checked> ").Append(Encoder.Encode(label))
                .Append("</label>");
        }

        body.Append("<div class=\"actions\"><button name=\"decision\" value=\"approve\">同意</button>")
            .Append("<button name=\"decision\" value=\"deny\" formnovalidate>拒绝</button></div></form>");
        return Layout("设备授权", body.ToString());
    }

    public static string Message(string title, string text) =>
        Layout(title, $"<h1>{Encoder.Encode(title)}</h1><p>{Encoder.Encode(text)}</p>");

    private static string Hidden(string name, string? value) =>
        $"<input type=\"hidden\" name=\"{Encoder.Encode(name)}\" value=\"{Encoder.Encode(value ?? "")}\">";

    private static string Layout(string title, string body) => $$"""
        <!doctype html>
        <html lang="zh-CN"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{Encoder.Encode(title)}}</title>
        <style>
        body { font: 16px/1.6 system-ui, sans-serif; max-width: 40rem; margin: 3rem auto; padding: 0 1rem; color: #222; }
        fieldset { border: 1px solid #ccc; border-radius: 8px; margin: 1rem 0; }
        label.block { display: block; margin: .5rem 0; }
        .muted { color: #666; font-size: .9em; }
        .actions { display: flex; gap: 1rem; margin-top: 1.5rem; }
        button { padding: .6rem 1.5rem; border-radius: 6px; border: 1px solid #888; background: #f7f7f7; }
        .error { color: #b00020; }
        </style></head><body>{{body}}</body></html>
        """;
}
