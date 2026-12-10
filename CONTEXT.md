# Lemonkuma Prober

舞萌DX（maimai DX）玩家数据缓存与查询服务。与水鱼查分器（DivingFish）、落雪咖啡屋（Lxns）互为同级的第三个 Prober，支持与二者双向拉取/推送玩家数据，而不只是在外面包一层聚合缓存。

## Language

**Prober（查分器）**:
帮玩家管理、同步、展示 maimai DX 游玩记录的服务。DivingFish、Lxns、以及本服务（Lemonkuma Prober）三者互为同级的 Prober——彼此不隶属，都可以作为玩家数据的权威来源，并支持互相同步（拉取/推送）。
_Avoid_: 把 Lemonkuma Prober 说成是"包在 DivingFish/Lxns 外面的一层"；三者是平级关系。

**Common 模型**:
DivingFish、Lxns、Lemonkuma Prober 三者各自数据格式的统一领域表示（玩家、成绩、曲目等）。各数据源的原始模型转换为 Common 类型后才在 Prober 内部使用或对外提供。
_Avoid_: 直接用某一个数据源的原始模型代表玩家数据的通用概念。

**第三方应用（App）**:
经玩家授权、以 OAuth 代表其访问 Lemonkuma 数据的独立程序，有独立身份、登记的回调地址与 scope，可被玩家单独撤销。
_Avoid_: 用「API Key」指代应用身份；把访问范围说成权限。

**Personal Token（个人令牌）**:
玩家只代表自己访问自己数据的凭据，用于自部署工具与导入脚本，可轮换、可撤销，不代表第三方应用。
_Avoid_: 与第三方应用的授权混用；跟随水鱼叫成 `Import-Token`。

**上游绑定（Link）**:
一个玩家对 DivingFish 或 Lxns 的一条 OAuth 授权关系，记录上游账号标识、已获 scope 与状态；是同步任务可执行的前提。
_Avoid_: 把绑定说成配置；把解绑说成注销。
