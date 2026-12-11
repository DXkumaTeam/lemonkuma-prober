using Lemonkuma.Prober.Persistence;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;

namespace Lemonkuma.Prober.Authorization.Server;

/// <summary>Server-rendered application console; forms post to the controller and errors re-render.</summary>
public static class ConsolePages
{
    private static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    public static string Index(string prefix, IEnumerable<App> owned, IEnumerable<App> pending, bool admin,
        string? notice)
    {
        StringBuilder body = new();
        body.Append("<h1>应用控制台</h1>");
        Notice(body, notice);
        body.Append("<p><a href=\"").Append(Encoder.Encode(prefix)).Append("/console/apps/new\">新建应用</a></p>");

        if (owned.Any())
        {
            body.Append("<h2>我的应用</h2><ul>");
            foreach (App app in owned)
            {
                body.Append("<li><a href=\"").Append(Encoder.Encode(prefix)).Append("/console/apps/")
                    .Append(app.Id).Append("\">")
                    .Append(Encoder.Encode(app.Name)).Append("</a> <span class=\"muted\">")
                    .Append(app.ReviewState).Append(" · ").Append(Encoder.Encode(app.ClientId))
                    .Append("</span></li>");
            }

            body.Append("</ul>");
        }

        if (admin)
        {
            body.Append("<h2>待审核</h2>");
            if (!pending.Any())
            {
                body.Append("<p class=\"muted\">没有待审核的应用。</p>");
            }
            else
            {
                body.Append("<ul>");
                foreach (App app in pending)
                {
                    body.Append("<li>").Append(Encoder.Encode(app.Name)).Append(" <span class=\"muted\">")
                        .Append(Encoder.Encode(app.ClientId)).Append(" · ")
                        .Append(string.Join(", ", app.Scopes.Select(x => x.Scope))).Append("</span>")
                        .Append(ReviewForm(prefix, app.Id)).Append("</li>");
                }

                body.Append("</ul>");
            }
        }

        return Layout("应用控制台", body.ToString());
    }

    public static string Form(string prefix, App? app, IReadOnlyList<string> redirectUris, string? secret,
        string? error, string? notice)
    {
        bool creating = app is null;
        HashSet<string> selected = app?.Scopes.Select(x => x.Scope.ToString()).ToHashSet() ?? [];
        StringBuilder body = new();
        body.Append("<h1>").Append(creating ? "新建应用" : "编辑应用").Append("</h1>");
        Notice(body, notice);
        if (error is not null)
        {
            body.Append("<p class=\"error\">").Append(Encoder.Encode(error)).Append("</p>");
        }

        if (!string.IsNullOrEmpty(secret))
        {
            body.Append("<p class=\"error\">client_secret（只显示这一次）：<code id=\"client-secret\">")
                .Append(Encoder.Encode(secret)).Append("</code></p>");
        }

        body.Append("<form method=\"post\" action=\"").Append(Encoder.Encode(prefix)).Append("/console/apps")
            .Append(creating ? "" : "/" + app!.Id).Append("\">");
        body.Append("<label class=\"block\">名称 <input name=\"name\" maxlength=\"20\" required value=\"")
            .Append(Encoder.Encode(app?.Name ?? "")).Append("\"></label>");
        body.Append("<label class=\"block\">描述 <input name=\"description\" maxlength=\"100\" value=\"")
            .Append(Encoder.Encode(app?.Description ?? "")).Append("\"></label>");
        body.Append("<label class=\"block\">主页 <input name=\"homepage\" maxlength=\"400\" value=\"")
            .Append(Encoder.Encode(app?.Homepage ?? "")).Append("\"></label>");
        body.Append("<label class=\"block\">部署形态 <select name=\"deployment_kind\">");
        foreach (DeploymentKind kind in Enum.GetValues<DeploymentKind>())
        {
            body.Append("<option value=\"").Append(kind).Append('"');
            if (app?.DeploymentKind == kind)
            {
                body.Append(" selected");
            }

            body.Append('>').Append(kind).Append("</option>");
        }

        body.Append("</select></label>");
        body.Append("<label class=\"block\">回调地址（每行一个，最多 10 个）<textarea name=\"redirect_uris\" rows=\"4\">")
            .Append(Encoder.Encode(string.Join('\n', redirectUris))).Append("</textarea></label>");

        body.Append("<fieldset><legend>权限</legend>");
        foreach (string scope in ScopeWire.All)
        {
            body.Append("<label class=\"block\"><input type=\"checkbox\" name=\"scope\" value=\"")
                .Append(Encoder.Encode(scope)).Append('"');
            if (selected.Contains(scope))
            {
                body.Append(" checked");
            }

            body.Append("> ").Append(Encoder.Encode(scope)).Append("</label>");
        }

        body.Append("</fieldset>");
        body.Append("<div class=\"actions\"><button>")
            .Append(creating ? "创建" : "保存").Append("</button></div></form>");

        if (!creating)
        {
            body.Append("<p class=\"muted\">状态：").Append(app!.ReviewState).Append(" · client_id：<code>")
                .Append(Encoder.Encode(app.ClientId)).Append("</code></p>");
            if (app.DeploymentKind == DeploymentKind.Confidential)
            {
                body.Append("<form method=\"post\" action=\"").Append(Encoder.Encode(prefix)).Append("/console/apps/")
                    .Append(app.Id)
                    .Append("/secret\"><button>重建 client_secret</button></form>");
            }

            body.Append("<form method=\"post\" action=\"").Append(Encoder.Encode(prefix)).Append("/console/apps/")
                .Append(app.Id)
                .Append("/delete\" onsubmit=\"return confirm('删除应用并撤销其全部授权？')\">")
                .Append("<button>删除应用</button></form>");
        }

        body.Append("<p><a href=\"").Append(Encoder.Encode(prefix)).Append("/console\">返回</a></p>");
        return Layout(creating ? "新建应用" : "编辑应用", body.ToString());
    }

    public static string Message(string prefix, string title, string text) =>
        Layout(title, $"<h1>{Encoder.Encode(title)}</h1><p>{Encoder.Encode(text)}</p>" +
            $"<p><a href=\"{Encoder.Encode(prefix)}/console\">返回控制台</a></p>");

    private static string ReviewForm(string prefix, Guid appId) =>
        $"<form method=\"post\" action=\"{Encoder.Encode(prefix)}/console/apps/{appId}/review\">" +
        "<button name=\"decision\" value=\"approve\">通过</button> " +
        "<button name=\"decision\" value=\"reject\">拒绝</button></form>";

    private static void Notice(StringBuilder body, string? notice)
    {
        if (notice is not null)
        {
            body.Append("<p class=\"error\">").Append(Encoder.Encode(notice)).Append("</p>");
        }
    }

    private static string Layout(string title, string body) => $$"""
        <!doctype html>
        <html lang="zh-CN"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{Encoder.Encode(title)}}</title>
        <style>
        body { font: 16px/1.6 system-ui, sans-serif; max-width: 44rem; margin: 3rem auto; padding: 0 1rem; color: #222; }
        fieldset { border: 1px solid #ccc; border-radius: 8px; margin: 1rem 0; }
        label.block { display: block; margin: .5rem 0; }
        input, textarea { width: 100%; box-sizing: border-box; }
        .muted { color: #666; font-size: .9em; }
        .actions { display: flex; gap: 1rem; margin-top: 1.5rem; }
        button { padding: .5rem 1.2rem; border-radius: 6px; border: 1px solid #888; background: #f7f7f7; }
        .error { color: #b00020; }
        code { word-break: break-all; }
        </style></head><body>{{body}}</body></html>
        """;
}
