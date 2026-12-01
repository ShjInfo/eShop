#if DEBUG && (WINDOWS || ANDROID)
namespace eShop.ClientApp.Views.Development;

// Visual-only fixture: shared production styles, no identity services, accounts or submit commands.
internal static class AuthInputStylePreview
{
    internal static bool Enabled =>
#if ESHOP_AUTH_INPUT_PREVIEW
        true;
#else
        false;
#endif
    internal static Page Create()
    {
        var body = new VerticalStackLayout { Padding = 20, Spacing = 16 };
        body.Add(new Label { Text = "输入框样式验收", FontSize = 16 });
        body.Add(new Label { Text = "仅检查外观与焦点，不登录、不注册；输入内容不会提交。", FontSize = 12, TextColor = Colors.Gray });
        void Section(string title, params string[] placeholders)
        {
            body.Add(new Label { Text = title, FontSize = 14, FontAttributes = FontAttributes.Bold });
            foreach (string placeholder in placeholders)
            {
                var entry = new Entry { Placeholder = placeholder, IsPassword = placeholder.Contains("密码"), Style = (Style)Application.Current.Resources["AuthInputEntryStyle"],
                    AutomationId = "PreviewInput" + body.Count, IsTextPredictionEnabled = false };
                body.Add(new Border { Style = (Style)Application.Current.Resources["AuthInputBorderStyle"], Content = entry });
            }
        }
        Section("登录输入框", "请输入用户名", "请输入密码");
        Section("注册输入框", "请输入用户名", "请输入密码", "请再次输入密码");
        var page = new ContentPage { Title = "输入框样式验收", Content = new ScrollView { Content = body }, BackgroundColor = Colors.White };
        page.SizeChanged += (_, _) => { if (page.Width > 0) body.WidthRequest = Math.Min(page.Width, 520); };
        body.HorizontalOptions = LayoutOptions.Center;
        return page;
    }
}
#endif
