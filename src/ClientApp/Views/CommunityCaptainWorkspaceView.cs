using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.Community;

namespace eShop.ClientApp.Views;

public sealed class CommunityCaptainWorkspaceView : ContentPageBase,IQueryAttributable
{
    private readonly ShopRegistrationService _service;
    private readonly AdminNavigationHost _host;
    private readonly CustomerContext _customers;
    private readonly VerticalStackLayout _body = new() { Spacing = 16, Padding = 16 };
    private readonly Label _message = BusinessPageTypography.Body("");
    private readonly VerticalStackLayout _content = new() { Spacing = 16 };
    private CancellationTokenSource _lifetime = new();
    private CommunitySnapshot _snapshot;
    private Guid? _districtId;
    private Guid? _nomineeId;
    private string _section = "工作台";
    private string _managementMode="list";
    private string _candidateName;
    private bool _editingDistrict;
    private string ManagementKey=>_managementMode switch {"create"=>"community-create","shops"=>"community-composition","appointments"=>"community-captains",_=>"community-districts"};
    private string ManagementTitle=>_managementMode switch {"create"=>"增加小区","shops"=>"店铺归属","appointments"=>"团长任命",_=>"小区列表"};
    private bool _busy;
    private bool _active;
    private bool _pickingCenter;
    private CustomerContext.Scope _account;
    private static readonly string[] Sections = ["工作台", "辖区店铺", "辖区客户", "事务服务", "投诉整改", "会议与处置", "通知活动", "履职交接", "办公地点", "辖区与任命"];
    private static readonly Dictionary<string,string> MenuKeys=new() { ["工作台"]="community-dashboard",["辖区店铺"]="community-shops",["辖区客户"]="community-customers",
        ["事务服务"]="community-work",["投诉整改"]="community-complaints",["会议与处置"]="community-decisions",["通知活动"]="community-notices",
        ["履职交接"]="community-reports",["办公地点"]="community-office",["辖区与任命"]="community-captains" };
    public void ApplyQueryAttributes(IDictionary<string,object> query)
    {
        if(query.TryGetValue("section",out var value)&&Sections.Contains(Uri.UnescapeDataString(value?.ToString()??"")))_section=Uri.UnescapeDataString(value.ToString());
        _managementMode=query.TryGetValue("mode",out var mode)&&mode?.ToString() is "list" or "create" or "shops" or "appointments"?mode.ToString():"appointments";
        _candidateName=query.TryGetValue("candidate",out var candidate)?Uri.UnescapeDataString(candidate?.ToString()??""):null;
        _editingDistrict=false;
        if(_host is {} host){host.UpdateCurrentSection(_section=="辖区与任命"?ManagementKey:MenuKeys[_section]);host.SetPageHeader(_section=="辖区与任命"?ManagementTitle:_section,"小区维护");}
        if(_snapshot is not null)Render();
    }

    public CommunityCaptainWorkspaceView(ShopRegistrationService service, CustomerContext customers)
    {
        _service = service; _customers = customers; Title = "小区团长工作台";
        _body.Add(_message); _body.Add(_content); Content = new ScrollView { Content = _body };
        AdminNavigationHost.WrapChild(this,"community-dashboard",true);
        _host=(AdminNavigationHost)Content;
    }
    protected override async void OnAppearing()
    {
        if(_pickingCenter){base.OnAppearing();return;}
        _active=true;_snapshot=null;_nomineeId=null;_districtId=null;_content.Clear();_message.Text="";
        base.OnAppearing();
        // The shared header may refresh the account. Bind the page only after that refresh.
        if(_host is {} host)await host.RefreshPlatformAccessAsync();
        if(!_active)return;
        _lifetime.Dispose(); _lifetime = new();
        _account = _customers.Current.Scope; _customers.Changed -= IdentityChanged;_customers.Changed += IdentityChanged;
        await Run(async ct=>
        {
            await Load(ct);
            if(!string.IsNullOrWhiteSpace(_candidateName)&&_snapshot?.Actor.Admin==true)
            {
                var found=await _service.CommunityAsync<CommunityPerson>("/candidates/resolve",ct,new(){Name=_candidateName});
                _nomineeId=found.Id;await Load(ct);
            }
        });
    }
    protected override void OnDisappearing()
    { if(!_pickingCenter){_active=false;_customers.Changed -= IdentityChanged; _lifetime.Cancel();} base.OnDisappearing(); }
    private void IdentityChanged()
    {
        if (_customers.IsCurrent(_account)) return;
        _lifetime.Cancel();
        Dispatcher.Dispatch(() => { _snapshot = null; _nomineeId=null;_districtId=null;_content.Clear();if(_host is {} host)host.ClearAccess(); _message.Text = "账号或后端已切换，请重新打开团长工作台。"; });
    }
    private async Task Run(Func<CancellationToken, Task> action)
    {
        if (_busy || _lifetime.IsCancellationRequested) return;
        _busy = true; _message.Text = "";
        try
        {
            if (!_customers.IsCurrent(_account)) return;
            await action(_lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception e) { if (_customers.IsCurrent(_account)) _message.Text = e is ShopOperationsRequestException or InvalidOperationException ? e.Message : "服务暂不可用，请刷新后重试。"; }
        finally { _busy = false; }
    }
    private async Task Load(CancellationToken ct)
    {
        var result = await _service.CommunityAsync<CommunitySnapshot>("", ct);
        ct.ThrowIfCancellationRequested(); if (!_customers.IsCurrent(_account)) return;
        _snapshot = result;
        if(Shell.Current is AppShell shell)await shell.RefreshMaintenanceAccessAsync(force:true);
        ct.ThrowIfCancellationRequested();if(!_customers.IsCurrent(_account))return;
        if(_host is {} host)host.RefreshAccess();
        if (!result.Districts.Any(d => d.Id == _districtId)) _districtId = result.Districts.FirstOrDefault()?.Id;
        Render();
    }
    private async Task Send(CommunityDistrict d, CommunityCommand command, CancellationToken ct)
    {
        await _service.CommunityAsync<CommunityDistrict>($"/districts/{d.Id}/commands", ct, command with { Version = d.Version });
        await Load(ct); _message.Text = "已保存。";
    }
    private Button Button(string title, Func<CancellationToken, Task> action)
    {
        var b = new Button { Text = title, FontSize = 14, MinimumHeightRequest = 44, HorizontalOptions = LayoutOptions.Start };
        b.Clicked += async (_, _) => await Run(action); return b;
    }
    private static Entry Entry(string hint, int maximum = 200) => new() { Placeholder = hint, MaxLength = maximum, FontSize = 14 };
    private static Editor Notes(string hint) => new() { Placeholder = hint, MaxLength = 4000, MinimumHeightRequest = 90, AutoSize = EditorAutoSizeOption.TextChanges, FontSize = 14 };
    private static Picker Choice(string title, IEnumerable<string> values)
    { var p = new Picker { Title = title, FontSize = 14 }; foreach (var value in values) p.Items.Add(value); return p; }
    private static string Value(Picker p) => p.SelectedIndex < 0 ? "" : p.Items[p.SelectedIndex];
    private static View Card(string title, params View[] children)
    {
        var stack = new VerticalStackLayout { Spacing = 10, Padding = 16 };
        stack.Add(BusinessPageTypography.Section(title)); foreach (var child in children) stack.Add(child);
        return new Border { Stroke = Color.FromArgb("#CEDBD2"), StrokeThickness = 1, Content = stack };
    }
    private string Person(Guid? id) => _snapshot.People.FirstOrDefault(p => p.Id == id)?.Name ?? (id.HasValue ? "关联客户" : "未关联客户");
    private string Shop(int? id) => _snapshot.Shops.FirstOrDefault(s => s.Id == id)?.Name ?? (id.HasValue ? "关联店铺" : "未关联店铺");
    private void Render()
    {
        _content.Clear();
        _content.Add(BusinessPageTypography.Body($"{_snapshot.Actor.Name} · {(_snapshot.Actor.Admin ? "平台管理员" : "小区团长")} · 平台已启用 {_snapshot.ActiveDistrictCount} 个小区"));
        _content.Add(Button("刷新", Load));
        var districts = _snapshot.Districts;
        if (districts.Length > 0)
        {
            var selector = Choice("负责小区", districts.Select(d => $"{d.Name} · {d.CaptainName}{(d.Active ? "" : "（已暂停）")}"));
            selector.SelectedIndex = Array.FindIndex(districts, d => d.Id == _districtId);
            selector.SelectedIndexChanged += (_, _) => { if (selector.SelectedIndex >= 0) { _districtId = districts[selector.SelectedIndex].Id; Render(); } };
            _content.Add(selector);
        }
        var available = Sections.Where(s => s != "辖区与任命" || _snapshot.Actor.Admin).ToArray();
        if (!available.Contains(_section)) _section = "工作台";
        if(_host is {} currentHost){currentHost.UpdateCurrentSection(_section=="辖区与任命"?ManagementKey:MenuKeys[_section]);currentHost.SetPageHeader(_section=="辖区与任命"?ManagementTitle:_section,_snapshot.Actor.Admin?"平台维护":"小区维护");}
        if(_snapshot.Actor.Admin)
        {
            var navigation = Choice("小区工作栏目", available); navigation.SelectedIndex = Array.IndexOf(available, _section);
            navigation.SelectedIndexChanged += (_, _) => { if (navigation.SelectedIndex >= 0) { _section = Value(navigation); Render(); } };
            _content.Add(navigation);
        }
        var district = districts.FirstOrDefault(d => d.Id == _districtId);
        if (_section == "辖区与任命") { Administration(district); return; }
        if (_section == "会议与处置") { Meetings(district); return; }
        if (district is null)
        { _content.Add(BusinessPageTypography.Body("当前账号尚无有效辖区任命。管理员可在“辖区与任命”建立小区并指定团长。")); return; }
        switch (_section)
        {
            case "办公地点":Office(district);break;
            case "工作台":
                _content.Add(Card("本小区运营", BusinessPageTypography.Body("团长是平台在本小区的全权代表，负责辖区店铺、客户及其他平台事务。"),
                    BusinessPageTypography.Body($"店铺 {district.Shops.Count}/{CommunityLimits.ShopsPerCaptain} · 客户 {district.Customers.Count}\n未结事项 {district.Work.Count(w => w.State is not ("已办结" or "已撤销"))} · 逾期 {district.Work.Count(w => w.DueAt < DateTimeOffset.UtcNow && w.State is not ("已办结" or "已撤销"))}")));
                Office(district);
                foreach (var w in district.Work.Where(w => w.State is not ("已办结" or "已撤销")).OrderBy(w => w.DueAt).Take(20)) WorkCard(district, w);
                break;
            case "辖区店铺":
                foreach (var id in district.Shops)
                {
                    var shop = _snapshot.Shops.FirstOrDefault(s => s.Id == id);
                    _content.Add(Card(Shop(id), BusinessPageTypography.Body(shop?.Disabled == true ? "已停用" : "正常"),
                        BusinessPageTypography.Body($"负责人：{shop?.OwnerName}\n地址：{shop?.Address}\n对外联系方式：{(string.IsNullOrWhiteSpace(shop?.Contact)?"未公开":shop.Contact)}"),
                        BusinessPageTypography.Body($"关联事项 {district.Work.Count(w => w.ShopId == id)}"),
                        Button("登记店铺事务", _ => { _section = "事务服务"; Render(); return Task.CompletedTask; })));
                }
                if (district.Shops.Count == 0) _content.Add(BusinessPageTypography.Body("暂无已分配店铺。"));
                break;
            case "辖区客户":
                foreach (var id in district.Customers) _content.Add(Card(Person(id), BusinessPageTypography.Body($"关联服务事项 {district.Work.Count(w => w.CustomerId == id)}")));
                if (district.Customers.Count == 0) _content.Add(BusinessPageTypography.Body("暂无已确认的小区客户关联。定位和消费不会自动建立关联。"));
                break;
            case "事务服务": case "投诉整改": case "履职交接":
                WorkForm(district);
                var kinds = _section == "投诉整改" ? new[] { "投诉", "巡查", "整改", "申诉" } : _section == "履职交接" ? new[] { "履职报告", "交接" } : [];
                foreach (var w in district.Work.Where(w => kinds.Length == 0 || kinds.Contains(w.Kind)).OrderByDescending(w => w.CreatedAt)) WorkCard(district, w);
                if (_section == "履职交接") History("辖区履职记录", district.History);
                break;
            case "通知活动": Notices(district); break;
        }
    }
    private (Picker Shops, Picker People, Func<int?> ShopId, Func<Guid?> PersonId) Targets(CommunityDistrict d)
    {
        var shops = _snapshot.Shops.Where(s => d.Shops.Contains(s.Id)).ToArray();
        var people = _snapshot.People.Where(p => d.Customers.Contains(p.Id)).ToArray();
        var sp = Choice("关联店铺（可选）", new[] { "不关联店铺" }.Concat(shops.Select(s => s.Name))); sp.SelectedIndex = 0;
        var pp = Choice("关联客户（可选）", new[] { "不关联客户" }.Concat(people.Select(p => p.Name))); pp.SelectedIndex = 0;
        return (sp, pp, () => sp.SelectedIndex > 0 ? shops[sp.SelectedIndex - 1].Id : null,
            () => pp.SelectedIndex > 0 ? people[pp.SelectedIndex - 1].Id : null);
    }
    private void WorkForm(CommunityDistrict d)
    {
        var kinds = _section == "投诉整改" ? new[] { "投诉", "巡查", "整改", "申诉" } : _section == "履职交接" ? new[] { "履职报告", "交接" } : new[] { "事务", "咨询", "需求", "巡查", "整改", "投诉", "申诉" };
        var kind = Choice("事项类型", kinds); kind.SelectedIndex = 0;
        var title = Entry("事项名称"); var text = Notes("具体情况、事实证据、需要协作的部门和办理要求");
        var target = Targets(d); var hasDue = new CheckBox(); var due = new DatePicker { Date = DateTime.Today.AddDays(3) };
        _content.Add(Card("登记事项", kind, title, text, target.Shops, target.People,
            new HorizontalStackLayout { Children = { hasDue, BusinessPageTypography.Body("设置办理期限"), due }, Spacing = 8 },
            Button("登记", ct => Send(d, new() { Action = "create-work", Kind = Value(kind), Name = title.Text ?? "", Text = text.Text ?? "",
                ShopId = target.ShopId(), PersonId = target.PersonId(), DueAt = hasDue.IsChecked ? new DateTimeOffset((due.Date ?? DateTime.Today).Date.AddDays(1).AddTicks(-1)) : null }, ct))));
    }
    private void WorkCard(CommunityDistrict d, CommunityWork w)
    {
        var note = Notes("办理意见、各方反馈、证据或重新打开的原因");
        var state = Choice("办理状态", w.State is "已办结" or "已撤销" ? new[] { "办理中" } : new[] { "待受理", "办理中", "待反馈", "待协作", "已办结", "已撤销" });
        state.SelectedIndex = state.Items.IndexOf(w.State); if (state.SelectedIndex < 0) state.SelectedIndex = 0;
        _content.Add(Card($"{w.Kind} · {w.Title}", BusinessPageTypography.Body($"{w.State} · {w.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm}\n{w.Detail}\n{(w.ShopId.HasValue ? Shop(w.ShopId) : "")}{(w.CustomerId.HasValue ? " · " + Person(w.CustomerId) : "")}"),
            BusinessPageTypography.Body(w.DueAt.HasValue ? $"期限：{w.DueAt.Value.ToLocalTime():yyyy-MM-dd}" : "未设期限"), note, state,
            Button(w.State is "已办结" or "已撤销" ? "重新打开事项" : "保存办理进度", ct => Send(d, new() { Action = "work", ItemId = w.Id, State = Value(state), Text = note.Text ?? "" }, ct))));
        if(w.State is not ("已办结" or "已撤销"))_content.Add(Button("请求平台协助并跟踪",ct=>Send(d,new() {Action="request-assistance",ItemId=w.Id,Text=note.Text??""},ct)));
        History("办理记录", w.Records);
        var evidence = new VerticalStackLayout { Spacing=8 };
        foreach(var file in w.Files) evidence.Add(Button($"查看证据：{file.Name}（{file.Length/1024}KB）",async ct=>
        {
            var result=await _service.CommunityAsync<CommunityFile>($"/districts/{d.Id}/files/{file.Id}",ct);
            ct.ThrowIfCancellationRequested();if(!_customers.IsCurrent(_account))return;
            var extension=file.ContentType=="application/pdf"?".pdf":file.ContentType=="image/png"?".png":".jpg";
            var path=Path.Combine(FileSystem.CacheDirectory,"community-evidence-"+file.Id.ToString("N")+extension);
            await File.WriteAllBytesAsync(path,result.Data,ct);await Launcher.Default.OpenAsync(new OpenFileRequest(file.Name,new ReadOnlyFile(path)));
        }));
        evidence.Add(Button("补充照片或 PDF 证据",async ct=>
        {
            var picked=await FilePicker.Default.PickAsync(new PickOptions { PickerTitle="选择 PNG、JPEG 或 PDF（最多5MB）" });
            if(picked is null)return;ct.ThrowIfCancellationRequested();
            await using var stream=await picked.OpenReadAsync();using var memory=new MemoryStream();
            var buffer=new byte[8192];int read;
            while((read=await stream.ReadAsync(buffer,ct))>0)
            {if(memory.Length+read>5242880)throw new InvalidOperationException("附件不能超过5MB。");await memory.WriteAsync(buffer.AsMemory(0,read),ct);}
            var extension=Path.GetExtension(picked.FileName).ToLowerInvariant();
            var type=extension==".pdf"?"application/pdf":extension==".png"?"image/png":extension is ".jpg" or ".jpeg"?"image/jpeg":"";
            await Send(d,new() {Action="attach",ItemId=w.Id,FileName=Path.GetFileName(picked.FileName),ContentType=type,Data=memory.ToArray(),Text="补充证据："+picked.FileName},ct);
        }));
        _content.Add(new CommunityToolkit.Maui.Views.Expander {Header=BusinessPageTypography.Section($"证据附件（{w.Files.Count}/10）"),Content=evidence});
    }
    private void History(string title, IEnumerable<CommunityHistory> records)
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        foreach (var r in records.Reverse().Take(100)) body.Add(BusinessPageTypography.Body($"{r.At.ToLocalTime():MM-dd HH:mm} · {r.ActorName} · {r.Action}\n{r.Text}"));
        _content.Add(new CommunityToolkit.Maui.Views.Expander { Header = BusinessPageTypography.Section(title), Content = body });
    }
    private void Notices(CommunityDistrict d)
    {
        var kind = Choice("类型", ["通知", "活动"]); kind.SelectedIndex = 0;
        var title = Entry("标题"); var text = Notes("通知内容或活动安排；居民自愿参与");
        _content.Add(Card("发布小区通知", kind, title, text, Button("发布并发送辖区私信", ct => Send(d, new() { Action = "notice", Kind = Value(kind), Name = title.Text ?? "", Text = text.Text ?? "" }, ct))));
        foreach (var n in d.Notices.OrderByDescending(x => x.CreatedAt))
        {
            var reason = Entry("撤回说明", 2000);
            var children = new List<View> { BusinessPageTypography.Body($"{n.Kind} · {(n.Withdrawn ? "已撤回" : "已发布")}\n{n.Text}\n已读 {n.ReadBy.Count} 人"+(n.Kind=="活动"?$" · 报名 {n.Participants.Count} 人\n"+string.Join("、",n.Participants.Select(id=>Person(id))):"")) };
            if (!n.Withdrawn) { children.Add(reason); children.Add(Button("撤回并保留记录", ct => Send(d, new() { Action = "withdraw-notice", ItemId = n.Id, Text = reason.Text ?? "" }, ct))); }
            _content.Add(Card(n.Title, children.ToArray()));
        }
    }
    private void Meetings(CommunityDistrict d)
    {
        _content.Add(BusinessPageTypography.Body("1～2 个小区由该区团长会同管理员协商一致后执行；3 个及以上小区经团长会议协商一致、报管理员备案后执行。备案无审批环节。"));
        if (d is not null && d.Active && d.CaptainId == _snapshot.Actor.Id)
        {
            var works = d.Work.ToArray(); var work = Choice("关联调查事项", works.Select(w => w.Title));
            var measure = Choice("处置措施", ["处罚", "停店", "恢复营业", "封号", "解封", "退款裁定"]);
            var targets = Targets(d); var note = Notes("事实依据、相关方说明、处置内容、范围及解除条件；修改决定须撤回后重新协商");
            var order = Entry("退款裁定填写原订单号"); var amount = Entry("裁定金额（退款时填写）"); amount.Keyboard = Keyboard.Numeric;
            _content.Add(Card("提报处置议题", work, measure, targets.Shops, targets.People, note, order, amount,
                Button("提交协商", ct => Send(d, new() { Action = "propose", ItemId = work.SelectedIndex < 0 ? null : works[work.SelectedIndex].Id,
                    Kind = Value(measure), ShopId = targets.ShopId(), PersonId = targets.PersonId(), Text = note.Text ?? "", OrderReference = order.Text ?? "",
                    Amount = decimal.TryParse(amount.Text, out var value) ? value : 0 }, ct))));
        }
        var all = _snapshot.Meetings.Concat(_snapshot.Districts.SelectMany(x => x.Decisions.Select(q => new CommunityMeeting(x.Id, x.Name, x.Version, q))))
            .GroupBy(x => x.Decision.Id).Select(g => g.First()).OrderByDescending(x => x.Decision.FiledAt).ToArray();
        foreach (var meeting in all)
        {
            var q = meeting.Decision;
            var district = _snapshot.Districts.FirstOrDefault(x => x.Id == meeting.DistrictId) ?? new CommunityDistrict { Id = meeting.DistrictId, Version = meeting.Version };
            var own = district.Active && district.CaptainId == _snapshot.Actor.Id;
            var note = Notes("协商意见、确认依据或执行说明");
            var children = new List<View> { BusinessPageTypography.Body($"{q.State} · 决定编号 {q.Id}\n{q.Reason}\n{(q.ShopId.HasValue ? Shop(q.ShopId) : Person(q.CustomerId))}\n{(q.Measure == "退款裁定" ? $"原单 {q.OrderReference} · 金额 {q.Amount:N2}" : "")}"),
                BusinessPageTypography.Body("协商确认：" + string.Join("、", q.Participants.Select(p => p.Name + (q.ConfirmedBy.Contains(p.Id) ? "（已确认）" : "（待确认）"))) + (q.JointWithAdmin ? q.AdminConfirmedBy.HasValue ? "；管理员已确认" : "；管理员待确认" : "")),
                BusinessPageTypography.Body(q.EvidenceSummary),
                BusinessPageTypography.Body(q.FilingNumber is null ? "尚无备案编号" : $"备案编号：{q.FilingNumber}"), BusinessPageTypography.Body(q.ExecutionResult) };
            foreach(var file in q.Evidence) children.Add(Button("议题证据："+file.Name,async ct=>
            {
                var result=await _service.CommunityAsync<CommunityFile>($"/districts/{meeting.DistrictId}/files/{file.Id}",ct);
                ct.ThrowIfCancellationRequested();if(!_customers.IsCurrent(_account))return;
                var path=Path.Combine(FileSystem.CacheDirectory,"community-meeting-"+file.Id.ToString("N")+(file.ContentType=="application/pdf"?".pdf":file.ContentType=="image/png"?".png":".jpg"));
                await File.WriteAllBytesAsync(path,result.Data,ct);await Launcher.Default.OpenAsync(new OpenFileRequest(file.Name,new ReadOnlyFile(path)));
            }));
            if (q.State == "协商中")
            {
                children.Add(note);
                if (q.Participants.Any(p => p.Id == _snapshot.Actor.Id) || q.JointWithAdmin && _snapshot.Actor.Admin)
                {
                    children.Add(Button("提交协商意见", ct => Send(district, new() { Action = "discuss", ItemId = q.Id, Text = note.Text ?? "" }, ct)));
                    children.Add(Button("本人确认协商一致", ct => Send(district, new() { Action = "confirm", ItemId = q.Id, Text = note.Text ?? "" }, ct)));
                }
                if (own)
                {
                    children.Add(Button("撤回议题", ct => Send(district, new() { Action = "withdraw-decision", ItemId = q.Id, Text = note.Text ?? "" }, ct)));
                    if (!q.JointWithAdmin) children.Add(Button("报管理员备案", ct => Send(district, new() { Action = "file", ItemId = q.Id }, ct)));
                }
            }
            if (own && (q.State == "已备案" || q.JointWithAdmin && q.State == "协商中"))
            {
                if (q.State == "已备案") children.Add(note);
                if(q.State=="已备案")children.Add(Button("撤回并重新协商",ct=>Send(district,new() {Action="withdraw-decision",ItemId=q.Id,Text=note.Text??""},ct)));
                children.Add(Button("执行本项决定", async ct =>
                {
                    if (await DisplayAlertAsync("核对处置决定", $"{q.Measure}\n{q.Reason}\n执行内容以本决定为准。", "执行", "返回"))
                        await Send(district, new() { Action = "execute", ItemId = q.Id, Text = note.Text ?? "" }, ct);
                }));
            }
            _content.Add(Card($"{meeting.DistrictName} · {q.Measure}", children.ToArray())); History("协商及执行记录", q.Records);
        }
    }
    private void Administration(CommunityDistrict d)
    {
        if(_managementMode=="list"&&!_editingDistrict)
        {
            _content.Add(BusinessPageTypography.Section($"小区列表 · 共{_snapshot.Districts.Length}个"));
            foreach(var item in _snapshot.Districts)
                _content.Add(Card(item.Name,BusinessPageTypography.Body($"{(item.Active?"已启用":"已暂停")} · 团长：{(item.CaptainId.HasValue?item.CaptainName:"未任命")} · 店铺：{item.Shops.Count}/100"),
                    Button("编辑小区",ct=>{_districtId=item.Id;_editingDistrict=true;Render();return Task.CompletedTask;}),
                    Button("编辑店铺构成",ct=>{_districtId=item.Id;_managementMode="shops";Render();return Task.CompletedTask;})));
            return;
        }
        if(_managementMode=="create")
        {
        var name = Entry("小区名称", 100); var reason = Notes("建立小区的依据与说明");
        _content.Add(Card("建立小区", name, reason, Button("建立", async ct =>
        { var result = await _service.CommunityAsync<CommunityDistrict>("/districts", ct, new() { Name = name.Text ?? "", Text = reason.Text ?? "" }); _districtId = result.Id;_managementMode="list";_editingDistrict=true; await Load(ct); })));
        return;
        }
        if (d is null) return;
        var people = _snapshot.People;
        if(_managementMode=="appointments")
        {
        _content.Add(Card("平台角色：小区团长",BusinessPageTypography.Body("由管理员任命，为平台在所负责管理小区的全权代表。每位团长最多管理100家店铺。")));
        var lookup=Entry("输入已注册账号的用户名，例如 Alice",200);lookup.Text=_candidateName;
        var captain = Choice("选择要任命的账号", new[] { "请选择账号" }.Concat(people.Select(p => p.Name)));
        captain.SelectedIndex = Array.FindIndex(people, p => p.Id == _nomineeId) + 1;
        var note = Notes("任命、调整或撤销原因；未完成工作由新团长接续办理");
        _content.Add(Card("任命小区团长",BusinessPageTypography.Body($"负责小区：{d.Name}\n当前团长：{(d.CaptainId.HasValue?d.CaptainName:"未任命")}"),lookup,
            Button("查找注册账号",async ct=>
            {var found=await _service.CommunityAsync<CommunityPerson>("/candidates/resolve",ct,new() {Name=lookup.Text??""});_nomineeId=found.Id;await Load(ct);_message.Text=$"已找到账号 {found.Name}，请填写任命理由后点击“任命”。";}),captain,note,
            Button("任命",ct=>Send(d,new() {Action="appoint",PersonId=captain.SelectedIndex>0?people[captain.SelectedIndex-1].Id:null,Text=note.Text??""},ct)),
            Button("撤销任命",ct=>Send(d,new() {Action="revoke-captain",Text=note.Text??""},ct))));
        }
        if(_managementMode=="list")
        {
        _content.Add(Button("返回小区列表",ct=>{_editingDistrict=false;Render();return Task.CompletedTask;}));
        var districtName = Entry("小区名称", 100); districtName.Text = d.Name;
        var active = new CheckBox { IsChecked = d.Active };
        var settingReason=Notes("辖区名称或启用状态调整原因");
        _content.Add(Card("辖区设置", districtName,
            new HorizontalStackLayout { Children = { active, BusinessPageTypography.Body("启用本小区") } },
            settingReason,Button("保存辖区设置", ct => Send(d, new() { Action = "configure", Name = districtName.Text ?? "", Active = active.IsChecked,
                PersonId = d.CaptainId, Text = settingReason.Text ?? "" }, ct))));
        CenterSettings(d);
        }
        if(_managementMode=="shops")
        {
        _content.Add(Card($"{d.Name} · 当前店铺构成",BusinessPageTypography.Body(d.Shops.Count==0?"尚未分配店铺。":string.Join("\n",d.Shops.Select(id=>Shop(id)))),BusinessPageTypography.Body($"共 {d.Shops.Count}/100 家店铺。店铺归属由管理员决定。")));
        var shops = _snapshot.Shops;
        var shop = Choice("店铺", shops.Select(s => s.Name));
        var customer = Choice("客户", people.Select(p => p.Name));
        var associate = Choice("关联操作", ["加入本小区", "移出本小区"]); associate.SelectedIndex = 0;
        var evidence = Notes("辖区归属依据、客户确认或交接说明；不得仅凭定位或消费建立关联");
        _content.Add(Card("店铺与客户归属", shop, customer, associate, evidence,
            Button("保存店铺归属", ct => Send(d, new() { Action = "shop", ShopId = shop.SelectedIndex < 0 ? null : shops[shop.SelectedIndex].Id, Active = associate.SelectedIndex == 0, Text = evidence.Text ?? "" }, ct)),
            Button("保存客户关联", ct => Send(d, new() { Action = "customer", PersonId = customer.SelectedIndex < 0 ? null : people[customer.SelectedIndex].Id, Active = associate.SelectedIndex == 0, Text = evidence.Text ?? "" }, ct))));
        }
        History("任命和辖区历史", d.History);
    }
    private void CenterSettings(CommunityDistrict d)
    {
        var pending=d.Center;
        var changed=false;
        var status=BusinessPageTypography.Body(pending?.Latitude is not null?"已设置小区中心，可在地图上查看和修改。":"尚未设置小区中心，请在地图选点。");
        var reason=Notes("设置或修改小区中心的原因（最多500字）");reason.MaxLength=500;
        async Task Pick(CommunityCenter point,CancellationToken ct,string hint)
        {
            if(_pickingCenter)return;
            _pickingCenter=true;
            try{
                var picker=new ShopLocationPickerView(_service.LocationMapUrl(point?.Latitude,point?.Longitude),selectionHint:hint){Title="选择小区中心"};
                await Navigation.PushModalAsync(picker);
                var selected=await picker.Selection;
                ct.ThrowIfCancellationRequested();
                if(!_customers.IsCurrent(_account)||_districtId!=d.Id||_snapshot?.Districts.SingleOrDefault(x=>x.Id==d.Id)?.Version!=d.Version)return;
                if(selected is {} p){pending=new(p.Latitude,p.Longitude);changed=true;status.Text="已选择小区中心，填写原因并保存后生效。";}
            }finally{_pickingCenter=false;}
        }
        _content.Add(Card("小区中心",status,
            new Label{Text="根据本小区正常运营且有有效位置的店铺建议中心，也可直接选点。地图确认后还需保存。",FontSize=BusinessPageTypography.CaptionSize},
            Button("根据本小区店铺建议中心",async ct=>{
                var suggestion=await _service.CommunityAsync<CommunityCenterSuggestion>($"/districts/{d.Id}/center-suggestion",ct);
                ct.ThrowIfCancellationRequested();if(!_customers.IsCurrent(_account))return;
                if(suggestion.DistrictId!=d.Id||suggestion.Version!=d.Version)throw new InvalidOperationException("小区资料已更新，请重新打开后设置中心。");
                if(suggestion.Center is null)throw new InvalidOperationException($"本小区共{suggestion.TotalShops}家店铺，暂无可计算中心的有效位置，请直接在地图上选点。");
                await Pick(suggestion.Center,ct,$"根据{suggestion.UsedShops}/{suggestion.TotalShops}家店铺的有效位置建议中心；可调整，确认后返回保存。");
            }),
            Button("地图查看与选点",ct=>Pick(pending,ct,"在地图选择小区中心，确认后返回填写原因并保存。")),reason,
            Button("保存小区中心",async ct=>{
                if(!changed||pending?.Latitude is null||pending.Longitude is null)throw new InvalidOperationException("请先在地图选择并确认小区中心。");
                if(string.IsNullOrWhiteSpace(reason.Text))throw new InvalidOperationException("请填写设置或修改小区中心的原因。");
                await Send(d,new(){Action="center",Center=pending,Text=reason.Text},ct);
            })));
    }
    private void Office(CommunityDistrict d)
    {
        var address=Entry("办公地址：小区、楼栋、门牌或独立服务点",300);address.Text=d.Office.Address;
        var hours=Entry("办公／服务时间",200);hours.Text=d.Office.Hours;
        var contact=Entry("对外服务电话或联系方式",100);contact.Text=d.Office.Contact;
        var latitude=Entry("地图纬度（可选）");latitude.Text=d.Office.Latitude?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var longitude=Entry("地图经度（可选）");longitude.Text=d.Office.Longitude?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        double? Coordinate(Entry input)
        {
            if(string.IsNullOrWhiteSpace(input.Text))return null;
            if(double.TryParse(input.Text,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var value))return value;
            throw new InvalidOperationException("经纬度须为有效数字。");
        }
        _content.Add(Card("团长办公地点",BusinessPageTypography.Body("作为正式服务联系点向本小区店铺与客户展示。"),address,hours,contact,latitude,longitude,
            Button("保存办公信息",ct=>Send(d,new() {Action="office",Office=new(address.Text??"",hours.Text??"",contact.Text??"",Coordinate(latitude),Coordinate(longitude)),Text="维护办公地点及服务时间"},ct))));
    }
}
