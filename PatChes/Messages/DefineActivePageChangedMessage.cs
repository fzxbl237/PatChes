namespace PatChes.Messages;

/// <summary>
/// define 区域内当前展示的页面（来自 SdtmDefineView 的 Segmented 选中项）。
/// 区域内子页面在再次导航时不一定会重新走 OnNavigatedToAsync，
/// 所以"页面是否可见"以这里广播的选中项为准。
/// </summary>
public sealed record DefineActivePageChangedMessage(string? ActivePage);
