# 邮件系统（按 3.8 客户端契约还原）

> 对应客户端 `Game_Module/Mail/MailController.js`、`MailModel.js`、`MailInstance.js`，协议字段来自 `protocol_final.proto` / `protocol_schema.json`，错误码与枚举值来自客户端 `Core_Define_Net/Protocol.js`，文案来自 `Tables/lang_multi_text/multitext.csv` 的 `Mail_<MailId>_Title/_Content/_Sender`。

## 1. 协议面（4 请求 + 3 推送）

| 方向 | msgId | 类型 | 字段（与客户端一致） |
|---|---|---|---|
| C→S | 20227 | `Nss` 阅读邮件 | 请求 `s5n:string` 邮件 ID |
| S→C | 23666 | `Fss` 阅读响应 | `Q4n, s5n, Y4n, ebs(阅读时间), jb_(过期时间)` |
| C→S | 15409 | `Vss` 领取附件 | 请求 `I7n:string[]`（客户端按 `mail_take_limit` 截断） |
| S→C | 26747 | `_Dss` 领取响应 | `Q4n, lbs: map<int32,int32>`（mailId → 新状态位） |
| C→S | 20816 | `Isy` 收藏切换 | 请求 `s5n:string, wsy:bool` |
| S→C | 17919 | `Tsy` 收藏响应 | `Q4n, jb_, s5n, Y4n` |
| C→S | 23960 | `Hss` 删除邮件 | 请求 `I7n:string[]` |
| S→C | 22089 | `jss` 删除响应 | `Q4n, _bs:string[]`（实际删除的 ID） |
| S→C 推送 | 20632 | `Gss` 邮件列表同步 | `sbs: L5s[]`（进世界、107 重连时下发） |
| S→C 推送 | 21273 | `kss` 新邮件通知 | `hbs: L5s, x9n: R5s`（发件原因，管理员可指定） |
| S→C 推送 | 29079 | `Oss` 删除通知 | `x9n: I5s, s5n`（过期扫描时 `x9n=0 Proto_OverTime`） |

### 邮件条目 `L5s`

| 字段 | 含义 | 本实现 |
|---|---|---|
| `s5n` | 邮件 ID（string，数字串） | 全局唯一递增（int32 范围，兼容 `lbs` 的 int32 键），持久化在 `data/mail_next_id.txt` |
| `Zxs` | 发送时间（秒） | Unix 秒（客户端 `i.Time = r.low`，需 ≤2^31） |
| `ebs` | 阅读时间 | 首次 20227 时写入 |
| `Y4n` | 状态位 | bit0=已读，bit1=附件已领，bit2=收藏（来自 `SetMailStatusByStatusCode`） |
| `F6n` | 重要等级 | 1=普通，2=重要（红点 `GetRedDotImportant`） |
| `tbs` / `P8n` / `ibs` | 标题 / 正文 / 发件人 | 模板覆盖或 `Mail_<configId>_*` 官服文案 |
| `v9n` | 邮件配置 ID（`mail.csv` 的 `MailId`） | 校验存在；客户端据此取 JumpId |
| `nbs` | 附件 `{s5n:int32 itemId, m9n:int32 count}` | 服务端模板定义并校验 `iteminfo` |
| `jb_` | 过期时间（秒），0=永不过期 | 过期判定 + 定时扫描推送 29079 |
| `Rsy` | 间隔邮件标记 | 按模板 `interval` 字段 |

## 2. 状态与错误码（来自客户端枚举）

- `400004` MailNotExist、`400005` MailAlreadyRead、`400006` NoMailCanGet、`400007` MailNoAttachment、`400008` MailAttachmentIsGet、`400009` MailAttachmentNotGet、`400010` MailNotRead、`400011` NoMailCanDelete、`400012` MailItemBagFull、`400014` MailOverSize、`400015` MailTakeLimit、`400016` MailAttachmentItemInvalidCount、`400017` MailAttachmentItemNoConf、`400018` MailNoConf、`10000` MailOutOfDate（客户端 `RequestPickAttachment` 对 `10000`/`400012`/`10008` 有专门提示）。
- 行为规则：
  - 20227：未读 → 置 bit0 并写 `ebs`；已读 → `400005`；过期先移除并回 `10000`。
  - 15409：每封必须存在、有附件、已读、未领；数量为正且物品存在；批量上限 `takeLimit`（默认 100）；所有邮件附件合计后按 `iteminfo.MaxStackableNum` 校验堆叠（否则 `400012`，全部不领）；成功后逐封置 bit1 并在 `lbs` 返回新状态位。
  - 20816：收藏/取消收藏；收藏上限 `favoriteSize`（默认 100），超出回 `400014`。
  - 23960：必须存在、非收藏、已读、且无未领附件；整批校验后删除，`_bs` 只回实际删除的 ID。
  - 过期邮件：定时扫描（`WUWA_MAIL_SWEEP_MS`，默认 15000ms）清理并向在线会话推送 `29079 (x9n=0)`；列表推送 20632 自动过滤过期邮件。

## 3. 邮件生成（官服没有客户端“发邮件”请求）

服务端在以下场景生成邮件（调用 `MailService.Send(player, spec)`）：
- 进世界 / 107 重连时推送当前邮箱；
- 管理端 HTTP：`POST /admin/mail/send`（需环境变量 `WUWA_ADMIN_TOKEN` 与请求头 `X-Admin-Token`）：

```bash
curl -X POST http://127.0.0.1:5500/admin/mail/send \
  -H "X-Admin-Token: $WUWA_ADMIN_TOKEN" -H 'Content-Type: application/json' \
  -d '{"playerId":100000001,"template":"compensation"}'
# 自定义：{"playerId":100000001,"configId":400037,"title":"...","content":"...","sender":"...","attachments":[{"itemId":50003,"count":100}],"expireSeconds":2592000,"level":1,"interval":false}
# 可选 "push":false 不发 21273；"reason":2 对应 R5s.Proto_Public
```

- `data/mail_templates.json`：模板。`title/content/sender` 留空时从 `multitext` 的 `Mail_<configId>_Title/_Content/_Sender` 取官服文案；`attachments` 元素 `{itemId,count}`；`autoSendOnCreate:true` 的模板在 101 建角时自动发送。
- `data/mail_config.json`：`mailSize`（邮箱容量，默认 1000）、`favoriteSize`（默认 100）、`takeLimit`（默认 100）、`maxAttachments`（20）、标题/正文长度限制。客户端从 `commonparam` 读取 `mail_size / MailFavoriteSize / mail_take_limit`，但原包提取的 3.8 配表缺该表，因此用本地文件提供；如后续拿到官方 commonparam 值可直接改这里。
- 存档：`mails` 数组随玩家存档原子写入；`mail_next_id.txt` 记录下一个全局邮件 ID。

## 4. 与官方契约的边界说明

- 协议、字段、状态位、错误码、推送时机均按客户端 JS 与协议表实现；
- 邮件 ID 采用全局唯一数字串（int32 内递增），符合 `lbs` 的 `map<int32,int32>` 键类型；官服具体 ID 生成规则不可考；
- 领取附件采用“整批原子”语义（任一封校验失败则整批不领并返回错误码）；客户端 `SetLastPickedAttachments` 能处理部分 map，但现有证据未规定官服必定部分成功；
- 附件入包校验只覆盖物品堆叠上限（`MaxStackableNum`），未实现整体背包格子容量（原服务端没有背包容量模型）；
- 邮箱容量、收藏上限、批领上限常量因缺少 commonparam 表而由 `data/mail_config.json` 提供；
- 自动发信（建角欢迎信）与运营发信属于服务端配置，官服邮件由运营/活动系统触发；核心协议行为不依赖它们。

## 5. 回归

```bash
python3 scripts/mail_regression.py
```
 `scripts/mail_check.js`（30 项）+ `scripts/mail_sweep_check.js`（2 项），结果见 `docs/TEST_RESULTS.md`。
