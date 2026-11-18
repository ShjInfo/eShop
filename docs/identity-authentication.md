# 统一身份与持久化登录会话

账号仍保存在原 PostgreSQL 身份库的 AspNetUsers 中。Id、用户名、PasswordHash、SecurityStamp 和店铺表的 OwnerId/OwnerSubject 均不通过这次迁移重写；平台 SQL Server 和店铺数据库不合并。JWT 的 sub 继续使用原账号 Id。

## 人员与权限

AccountPersonBindings 是账号与平台人员关联的权威目录，UserId 为主键并关联 AspNetUsers，PersonGuid 具有唯一约束。迁移导入已有 global_person_id Claim，兼容 GUID 的 D/N 格式；遇到无效、跨账号重复或一个账号对应多个人员时，整个迁移停止并回滚，不通过猜测用户名修复。旧 Claim 保留为兼容投影，新增关联由统一目录维护。尚未关联的账号首次使用时分配稳定人员标识，注册游客升级保留同一账号及人员标识。

平台管理员策略统一要求当前 Registered 身份、PlatformAdministrators 角色、platform-admin 授权范围，且不能是 Guests。店主权限使用统一人员标识及实际店铺归属，不因“是店主”自动获得平台角色。平台管理继续核验 SQL Server 中的有效人员与角色。

所有使用公共认证组件的受保护请求均通过身份服务读取数据库中的当前账号状态；新访问令牌还核验持久化会话。实时核验投影当前角色和允许保留的授权范围，撤销角色不能继续使用旧角色/旧 scope。身份服务不可达时不放行受保护请求。开发环境也必须遵守同一规则，已删除自动构造开发管理员的认证处理器。

店铺归属统一由 ASP.NET Core 的 OwnedResourceHandler（AuthorizationHandler<OwnershipRequirement, OwnedResource>）判断。资源必须由服务端从实际 Shop/ShopInstance/ShopApplication 数据加载；商品管理、自有主机代理、申请图片/签署归档和安装配置领取使用 IAuthorizationService.AuthorizeAsync。资源被停用、人员不匹配、没有当前授权范围或角色时拒绝。平台审核权限仍单独检查平台数据库中的有效平台人员；平台角色本身不能冒充店主。按当前账号隔离的草稿、申请列表及事务中的冲突检查继续保留数据库查询条件作为边界。Shop.API 的分类维护、评价回复、库存查询与调整、运单查询与发货、店铺资料修改和订单镜像写入统一要求本店店主身份；有效游客、普通注册客户、其他店主及仅有平台角色的账号不能调用。公开目录、游客评价及报价仍保留原访问方式。

内置 admin 的独立人员保护、角色、账号名称保护和密码重置工具保留。账号密码修改、管理员密码重置会改变 SecurityStamp，旧会话和刷新凭据随即失效。

角色成员关系保存在 AspNetUserRoles，角色授权范围保存在 AccountRolePermissions。迁移只导入一次原默认范围，后续重启不覆盖后台修改。管理员可通过 GET /api/identity/admin/role-permissions 查询、PUT /api/identity/admin/role-permissions/{roleId} 修改，变更及审计在同一事务提交；撤销范围对已发令牌也即时生效。

平台客户启停通过 PUT /api/identity/admin/accounts/{personGuid}/status 同步身份库状态。停用先锁定身份账号、撤销会话，再更新平台人员状态；启用顺序相反，部分失败时仍保持禁止访问，可重试。启停保留原密码、账号 Id、人员及店铺归属，内置 admin 不允许停用。

## 接口与客户端

| 接口 | 用途 |
| --- | --- |
| POST /api/identity/auth/login | 用户名、密码、MachineId；由服务器确定角色与授权范围 |
| POST /api/identity/auth/refresh | RefreshToken、MachineId；持久化刷新凭据轮换 |
| POST /connect/introspect | Duende 标准 RFC 7662 令牌检查，使用服务端凭据认证调用方 |
| GET /api/identity/auth/context | 验证访问令牌并返回当前账号、人员、角色、scope 和会话状态 |
| POST /api/identity/account/session | 原启动同步接口，兼容原有效登录；自动升级到持久化会话 |
| POST /api/identity/account/logout | 撤销当前会话，并返回新游客身份 |
| GET /api/identity/admin/sessions?subjectId=... | 管理员查询 Duende 服务端会话元数据，不返回票据或令牌 |
| POST /api/identity/admin/sessions/revoke | SubjectId、可选 SessionId；撤销一个会话或账号全部会话 |

ClientApp 密码登录和新刷新流程使用本项目接口，不向移动客户端要求保管客户端秘密。有效的旧会话在同步时领取新刷新凭据；尚未升级的旧刷新凭据可通过原 /connect/token 完成兼容过渡。新的刷新凭据以 eshop.rt. 开头，不发送到旧接口。游客创建和退出改为服务内调用，不再绕经公网地址回调自身。

AccountSessions 保存账号、观察到的设备描述、SecurityStamp、创建时间、绝对到期时间和撤销时间。注册账号刷新期限为 30 天，当前新会话访问令牌最长 15 分钟；游客保留原两小时访问期限和三天游客有效期。AccountRefreshCredentials 只保存随机刷新凭据的 SHA256，不保存明文。每次刷新轮换凭据；已消费凭据再次出现会撤销整个会话。修改密码、重置密码、账号锁定、退出及会话过期均使相应访问或刷新请求失效。临时网络故障不会使客户端清除仍可重试的登录凭据。

MachineId、宿主机、IP 和域名均不能作为账号证明或权限来源。MachineId 只作为审计元数据，合法刷新凭据在设备描述变化时仍对应同一数据库账号和人员。游客升级要求经过验证的游客访问令牌；仅提交相同 MachineId 不得认领已有游客，也不从设备记录推断注册身份。匿名游客创建（包括兼容 guest grant）始终分配新的随机身份；RequestId、session_request_id、游客用户名和邮箱都不是身份凭据，重复提交也不能恢复已有或已撤销的游客。已有游客必须携带有效访问令牌同步会话。

## 客户密码复位

当前以后台管理员手工复位为主流程。短信验证码和邮件验证暂留作后续方案，不对用户开放注册验证、资料验证和自助找回入口；身份服务 `RecoveryDelivery:Enabled` 默认为 `false`，相应接口返回 503，即使已配置发送账号也不会因此自动开放。后续启用需要同时开放客户端入口、显式启用服务端开关并完成真实渠道验证。

客户列表每条记录提供“密码复位”。仅当前有效的平台管理员可操作，必须填写原因并再次输入自己的密码。系统管理员、其他平台管理员、本人、游客和长期停用账号不允许通过客户入口复位；管理员本人使用个人资料中的修改密码流程。

复位原因去除首尾空白后必须为 1 至 2000 字，客户端和身份服务均校验。原因写入 `ActivityLog.Reason` 和 `Comment`，日志类型为 `Customer.PasswordReset`（客户密码手工复位），关联操作人、客户和操作时间；同时保留 `password_reset_issued` 安全审计事件。两种日志与复位状态在同一事务提交，后台“活动日志”可查看。日志类型未启用时拒绝复位，避免缺少记录；不记录管理员密码、明文复位码或客户新密码。迁移 `ManualPasswordResetActivityLog` 新增该日志类型。

确认后立即标记账号必须复位，撤销原访问令牌和刷新会话，原密码不能继续登录。系统返回 128 位随机复位码，仅显示本次；管理员核实客户身份后通过可靠渠道交付。当前版本不自动发送短信、邮件或站内消息。复位码有效期 30 分钟，最多尝试 5 次；同一客户每分钟最多生成一次，新码覆盖旧码。服务只保存 SHA256，不保存或记录明文复位码、管理员密码或客户新密码，响应禁止缓存，转发不会自动重试不确定的复位请求。

客户在登录页选择“使用复位码设置新密码”，填写用户名、复位码及两次新密码（至少 8 位并满足现有 ASP.NET Identity 密码策略）。新密码不能与原密码相同。成功后复位码立即失效，客户使用新密码重新登录，系统不自动登录。临时登录锁定随成功复位清除，长期停用状态不能由复位绕过。复位码过期或尝试次数耗尽后需联系管理员重新生成，不能恢复使用旧密码。

身份服务 `POST /api/identity/admin/users/{userId}/reset-password` 接收 AdminPassword、Reason，经平台管理服务 `/api/platform/customers/accounts/{userId}/reset-password` 转发；旧的固定 `123456` 入口和个人资料页的客户复位表单已移除。客户完成接口为 `POST /api/identity/auth/password-reset`，接收 UserName、ResetCode、NewPassword、ConfirmPassword。生成和完成复位分别记录 `password_reset_issued`、`password_reset_completed`，与身份变更在同一事务提交。

迁移 `CustomerPasswordRecovery` 为账号新增 `PasswordResetRequired`（默认 false），并创建 `CustomerPasswordResets`，不会重写已有密码、账号编号、人员关联或角色。流程参考 [OWASP 密码恢复建议](https://cheatsheetseries.owasp.org/cheatsheets/Forgot_Password_Cheat_Sheet.html) 的随机、限时、一次性凭据及会话撤销要求。

## 手机和邮箱自助找回密码（预留方案，当前关闭）

以下为保留的实现设计与启用后的行为，当前客户端不显示相关入口，服务端开关默认关闭。

注册页可选填邮箱、手机号之一或两者；填写的联系方式必须先接收并验证验证码，注册事务再消费验证凭据并设置 EmailConfirmed / PhoneNumberConfirmed。未填写仍可正常注册。已有客户可在“我的 → 个人资料”先保存联系方式，再点击“验证邮箱”或“验证手机号”并填写验证码。只改昵称等无关字段不会清除验证状态，修改联系方式会清除对应验证状态。旧账号中未验证的邮箱、占位手机号不会自动变为可用于找回的联系方式。

登录页“忘记密码？通过手机或邮箱找回”支持直接填写已验证的联系方式。大陆 11 位手机号规范为 +86，其他号码填写 E.164 国际格式；邮箱按 ASP.NET Identity 的规范化值匹配。若一个已验证联系方式对应多个历史账号，不猜测账号或转移归属，需联系管理员处理。系统管理员、平台管理员、游客和长期停用账号不使用此客户找回入口。

验证码为随机 8 位数字，10 分钟有效，最多校验失败 5 次；数据库保存 PBKDF2 校验值，不保存明文验证码。验证后的注册凭据为随机 256 位值，数据库仅保存 SHA256，只能消费一次。新验证码确认发送成功后使同用途旧码失效；发送失败不能使原有有效码失效。同一联系方式每 60 秒最多申请一次、每小时最多 5 次；接口按来源 IP 每分钟最多 10 次。

找回接口对不存在、未验证、重复绑定、停用或无权限的账号返回相同提示，不返回联系方式是否存在或任何验证码。发送走后台有界队列，接口不等待 SMTP / 短信供应商响应，并对查询耗时作统一下限处理。请求找回不会锁定账号、修改密码或撤销会话；只有凭验证码完成设置新密码后，才撤销全部旧登录和刷新凭据，以及其他未消费的找回码、管理员复位码。验证码绑定当时的账号、安全戳、联系方式和验证状态，修改联系方式或密码后旧码失效；账号变为游客、平台管理员或长期停用后也不能继续找回。成功后重新登录，不自动签发令牌。

验证码发送队列在当前身份服务进程内，最多 512 条、4 个发送任务；进程重启或发送超时可能需要用户等待限流窗口后重新获取。服务只在供应商确认接收后将挑战标记为可验证，不自动重试不确定的发送。后台日志只记发送通道和异常类型，避免供应商错误正文泄露收件人或验证码。

### 实际发送配置

邮件使用 MailKit，通过 SMTP TLS 发送（587 强制 STARTTLS，465 使用直接 TLS），校验证书，不回退明文。短信接口面向运营方配置的 HTTPS 网关，POST JSON 为 `to`（E.164）、`message`、`purpose`、`code`，可通过 Bearer ApiKey 认证；网关应负责适配阿里云、腾讯云等供应商的签名和审核模板，并仅在供应商接收成功时返回 2xx。网关地址只能由服务端配置，客户端不能指定。当前不内置任何真实发送账号，也不使用开发环境“打印验证码”的回退。

开发时通过 Identity.API 用户秘密配置，生产时使用对应环境变量或部署秘密：

```powershell
dotnet user-secrets set "RecoveryDelivery:Email:Host" "smtp.example.com" --project src/Identity.API
dotnet user-secrets set "RecoveryDelivery:Email:Port" "587" --project src/Identity.API
dotnet user-secrets set "RecoveryDelivery:Email:From" "noreply@example.com" --project src/Identity.API
dotnet user-secrets set "RecoveryDelivery:Email:UserName" "noreply@example.com" --project src/Identity.API
# 在本机配置 RecoveryDelivery:Email:Password（供应商的 SMTP 授权码），不要提交到源码。
dotnet user-secrets set "RecoveryDelivery:Sms:Endpoint" "https://sms-gateway.example.com/messages" --project src/Identity.API
# 在本机配置 RecoveryDelivery:Sms:ApiKey，不要提交到源码。
```

未配置某个渠道时，发送入口统一返回 503 和“发送服务尚未配置”的提示，不能将本地集成测试通过当作真实邮件或短信已送达。接通供应商后，需分别用运营方授权的测试邮箱和手机号验证投递。

接口均位于 `/api/identity/contact`：`registration/send` 申请注册验证码，`binding/send`（需登录）验证已保存的联系方式，`verify` 校验验证码并返回注册凭据或确认绑定，`recovery/send` 申请找回验证码，`recovery/complete` 设置新密码。所有响应禁止缓存。迁移 `VerifiedContactRecovery` 只创建 ContactCodeChallenges，不重写已有账号、密码、人员关联或店铺归属。

## 标准令牌检查与服务端会话

平台内部 API 使用 Duende /connect/introspect：POST 表单 token，Basic 身份 account-validation。Identity:IntrospectionSecret 仅供后端部署配置，Aspire 通过秘密参数 identity-introspection-secret 注入各平台服务，Identity 启动时将其 SHA256 写入 ApiValidationCredentials 并记录配置事件；检查端点读取数据库中的哈希和 Active 状态验证凭据，不向客户端/店铺安装包分发该秘密。正式部署应为各相关服务配置一致的秘密参数。禁用数据库中的服务凭据不会被普通重启自动重新启用。

DatabaseTokenValidator 是 Duende ICustomTokenValidator 扩展：在框架完成令牌验证后，再核验数据库中的账号、人员、SecurityStamp、会话、最新角色和允许保留的范围，返回当前投影并记录 token_introspected 审计。没有令牌检查凭据或检查失败时不放行；未缓存检查结果。失效令牌采用标准 active:false，scope 为标准空格分隔字符串。现有 /api/identity/auth/context 保留兼容用途，自有主机代理客户端显式设置 Identity:UseLegacyAccountContext=true，仍读取同一数据库权限及会话，不携带平台内部凭据。

DatabaseIdentityEventSink 将协议事件的名称、事件编号和结果落库，涵盖失效令牌检查等框架事件；不序列化原始事件对象，以免把其中可能包含的明文令牌写入审计。使用独立数据库作用域，避免审计保存意外提交调用者尚未完成的业务变更。

OperationalDbContext 使用同一 PostgreSQL 身份库，独立 __OperationalMigrationsHistory 管理 Duende ServerSideSessions、PersistedGrants 等表。浏览器登录启用 AddServerSideSessions；MAUI 的会话关联到服务端票据，AccountSessions.ServerSessionKey 保存对应关系。旧有效会话启动时迁移，保留原会话 Id、身份、刷新凭据与绝对过期时间；只导入尚无关联的有效旧记录。已有服务端会话被删除后不能通过重启重新创建。

退出、停用、刷新凭据重放、改密及管理员撤销通过 ISessionManagementService 清理服务端会话和协议授权，同时关闭兼容会话并记录审计。访问和刷新同时检查服务端记录，因此直接通过 Duende 撤销也会使旧 JWT 和旧刷新凭据失效。全部撤销还更新 SecurityStamp，覆盖没有会话标识的历史令牌。AccountRefreshCredentials 暂保留，作为现有 eshop.rt. 刷新协议的兼容层，不能绕过服务端会话。撤销跨两个 DbContext 按先禁止访问的顺序执行，部分失败保持拒绝，可重试。

本阶段不接入 Duende.BFF。当前项目使用 IdentityServer 7.3.2；正式使用服务端会话需核实 Duende 许可包含该功能，开发测试通过不表示已验证生产许可。

## 数据库审计

AccountSecurityEvents 记录人员关联及导入、会话签发、登录失败、刷新轮换、刷新重放撤销、退出撤销、身份核验和授权变更。记录包含账号 Id、操作者 Id、人员标识、会话 Id、时间、事件、结果和必要的权限/设备观察信息，不保存密码、访问令牌或刷新凭据。角色变更与其审计事件在同一数据库事务中提交，店主授权同样记录操作者与目标人员。

管理员通过 GET /api/identity/admin/security-events?userId=...&sessionId=...&take=50 查询，最多返回 100 条；普通账号不能查询此接口。人员目录、角色成员关系及会话记录是授权依据，审计是可追溯记录，不可反过来根据设备、宿主机或客户端提交的描述授予权限。

这一阶段保留现有 JWT 签名、发现地址以及浏览器 OIDC 兼容入口。Duende 仍负责现有协议与签名适配，账号、人员、权限来源和 ClientApp 登录/刷新业务已由项目服务管理；没有在此阶段删除浏览器使用的 OIDC 入口或强制全员重设密码。

## 迁移与核对

系统运行日志通过 ServiceDefaults 的 `PostgresLog` provider 写入 identitydb.`Log`。收集 Error/Critical，以及带异常的其他级别日志，附服务/分类、堆栈、TraceId 和可用的请求账号/IP/路径；不收集请求正文、查询参数、认证头，常见密码和令牌内容会遮蔽。写入使用独立连接与事务；最多缓存 2048 条，数据库失败每 5 秒重试，队列满时标准日志继续保留。进程崩溃或缓存耗尽时不能保证全部入库，控制台和 OpenTelemetry 仍保留原日志。

主 AppHost 为后端项目注入 `ConnectionStrings:systemlogs`；独立部署需将该连接指向中央 identitydb，Identity 自身也可复用 `ConnectionStrings:identitydb`。ClientApp 启用诊断时本地保留最多 50 条错误，每 30 秒分批上报心跳；服务端逐条保存到 `Log`，仅在上报成功后清除已确认的本地记录。客户端来源包括 ILogger、未处理异常、未观察任务异常及已有请求诊断记录。运行诊断与账户活动 `ActivityLog` 分别查询。

后台“日志查看”读取 PostgreSQL identitydb 的 `Log` 表（`PlatformSystemLog` 迁移），独立于 `ActivityLog`。字段参照旧系统：Id、LogLevelId、ShortMessage、FullMessage、IpAddress、PersonId、PageUrl、ReferrerUrl、CreatedOnUtc；PersonId 适配为可空的 Identity 账号主键。查询仅允许当前有效的平台管理员，按时间和编号倒序分页，匿名日志也会显示。该入口提供现有记录查看，不导入旧 wjzc 日志。

客户状态修改通过身份库事务提交，必须填写 1 至 2000 字理由，并提供原状态和操作编号以防覆盖与重复提交。停用同时撤销会话。`CustomerStatusActivityLog` 迁移参照旧系统建立 `ActivityLog`（Id、ActivityLogTypeId、PersonId、Comment、CreatedOnUtc）及 `ActivityLogType`（Id、SystemKeyword、Name、Enabled）；PersonId 适配为当前 Identity 账号字符串主键，记录操作管理员，类型外键关联保留。日志额外保存目标账号、修改前后状态、理由与唯一操作编号。日志失败时状态及会话撤销一并回滚。两表位于 PostgreSQL identitydb，运行时不连接旧 wjzc 数据库。

运行前备份身份库，启动时通过 UnifiedAccountSessions 迁移创建目录和会话表。迁移完成后核对非游客账号 Id/PasswordHash/SecurityStamp 指纹和店铺 OwnerId/OwnerSubject/PersonGuid 快照。数据库回滚不会删除原账号与旧关联 Claim，但新持久化登录会话需重新登录。

本次开发库迁移前发现两条店铺 OwnerSubject 指向当前身份库已不存在的旧账号；其中 test-a 仍保留原人员关联，shjinfo 登录账号缺失。上述历史归属原样保留，未按名称补建账号或转移给其他账号。恢复历史账号需单独确认身份来源。

隔离测试使用临时 PostgreSQL 数据库，覆盖旧 Claim 导入、密码与 Id 保留、登录、重启续期、轮换与重放撤销、当前权限投影、跨服务鉴权、退出撤销、密码重置、设备变化不改变身份、到期、游客注册保留身份、授权审计查询以及开发环境不能绕过认证。

2026-11-05 在主仓库完成框架迁移验证：认证与归属专项 26 项、平台管理 82 项（含真实 PostgreSQL 安装/重装保留数据及代理接入）、客户端 199 项、网关 3 项全部通过。开发身份库迁移前后正式账号身份/密码指纹相同，店铺归属快照相同，原有效会话已关联到 Duende 服务端记录。自有主机通用包的运行文件已重新发布，内容指纹变化会产生新的不可变包标识，旧包缓存继续可用。
