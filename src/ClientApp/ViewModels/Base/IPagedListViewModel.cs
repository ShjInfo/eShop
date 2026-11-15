namespace eShop.ClientApp.ViewModels.Base;

/// <summary>
///     分页列表页的绑定契约。
/// </summary>
/// <remarks>
///     <para>
///         AdminListStyles.xaml 里的 PagingBarTemplate 绑定了 PageText、PreviousCommand、NextCommand
///         三个成员。ControlTemplate 被多个页面复用，模板自身无法知道宿主页面 VM 的类型；
///         若只靠注释约定，将来新增页面漏掉其中一个成员时绑定会**静默失败**——
///         分页栏显示空白、翻页按钮点了没反应，而编译不报任何错，很难排查。
///     </para>
///     <para>
///         因此让所有接入该模板的 VM 实现本接口，模板里的 x:DataType 指向它，
///         三个绑定就都变成编译期校验：漏成员直接编译失败，而不是运行时静默空白。
///     </para>
///     <para>
///         命令类型必须是 <see cref="IAsyncRelayCommand" />，因为两个命令都由
///         <c>[RelayCommand]</c> 标注的异步方法生成；按钮的启用态由 CanExecute 自动驱动，
///         所以 CanExecute 里要把「正在加载」也算进去，否则连点会并发翻页。
///     </para>
/// </remarks>
public interface IPagedListViewModel
{
    /// <summary>分页信息文本，形如「共 N 条 · 第 X / Y 页」。</summary>
    string PageText { get; }

    /// <summary>上一页命令，CanExecute 返回「能否上一页」。</summary>
    IAsyncRelayCommand PreviousCommand { get; }

    /// <summary>下一页命令，CanExecute 返回「能否下一页」。</summary>
    IAsyncRelayCommand NextCommand { get; }
}
