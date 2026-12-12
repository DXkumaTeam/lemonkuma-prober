# Human-Facing Pages Move to a Separate Frontend

决定把三处浏览器界面——授权同意页、设备码确认页、应用控制台——从后端的 `StringBuilder` 页面迁到一个独立前端仓（`lemonkuma-frontend`），部署时与后端同域、按子路径分流：前端拥有 `/authorize`、`/device`、`/console`、`/bind`，后端只保留 JSON API（`/api/authorize`、`/api/device`、`/api/apps`）、OAuth 协议端点与 `/.well-known`。授权服务器的 metadata 用 `Hosting:FrontendBaseUrl` 指向页面，缺省同发行人地址；Lxns 绑定的回调改为 302 到前端 `/bind?status=…`。

## Motivation

前端页面原本是控制器里手拼的 HTML，靠 `HtmlEncoder` 维持转义纪律；三个页面都要表单、状态和错误呈现，版式一改就要动 C# 字符串，测试也得解析 HTML。WebAPI 的主体（协议端点、数据面）却全是 JSON。把页面拆走后端点契约单一（只有 JSON），前端可独立迭代与类型化，后端测试只断言数据，不再关心标记。

同域而不是独立 origin：占位登录头 `X-Kuma-User` 由前置代理注入，同域下对页面与 API 一视同仁，不必引入 CORS、cookie 或第二套凭据传递。分源只到"子路径"这一层。

## Consequences

- 后端不再出任何 HTML；`OAuthPages`、`ConsolePages` 及其 HTML 断言删除。OAuth 错误响应在已注册回调时用 `{redirect}` 交给前端跳转，未注册时才是 4xx JSON。
- 前端没有部署时，浏览器直接打开 `/authorize` 等会 404；可先按 `docs/frontend-contract.md` 用 curl 调 API。
- 页面文案（scope 说明、预设组）从后端搬到前端；后端只给 scope 标识。
- `Hosting:FrontendBaseUrl` 成为部署必读项；与 `Hosting:PathBase` 组合时由代理保证页面与 API 同一前缀。

## 补充：部署镜像内置前端（2026-12-12）

仓分开，部署不分开：镜像构建时按 `FRONTEND_SHA` 从公开前端仓取指定提交、构建静态产物并放进
`wwwroot`，由应用自己按页面前缀回退到 `index.html`；API 路径不参与回退，未知 API 仍是 JSON 404。
这保持了 ADR 的同源前提，又去掉了"代理要分别伺候静态根目录与 API"的部署形态。

没有引入 YARP：前后端在同一进程同一镜像里，`UseStaticFiles` 加页面前缀中间件已经是原生最短路径；
YARP 只有在后端要代理到另一个服务时才值得。代价是镜像与前端提交耦合——CI 把前端 main 的 sha 传进
`docker build`，可回查；前端仍是独立仓、独立 CI。

