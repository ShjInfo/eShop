using System.Text.RegularExpressions;

namespace eShop.Identity.API.Services;

public sealed record UsernameReviewResult(bool Approved, string Message);

public static partial class UsernameReviewPolicy
{
    private static readonly string[] ForbiddenTerms = ["违法", "诈骗", "色情", "客服", "管理员", "系统"];

    public static UsernameReviewResult Review(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return new(false, "用户名审核未通过：用户名不能为空。");

        var normalized = username.Trim();
        if (normalized.Length is < 3 or > 32)
            return new(false, "用户名审核未通过：长度必须为 3 到 32 个字符。");

        if (!AllowedCharactersRegex().IsMatch(normalized))
            return new(false, "用户名审核未通过：只能使用字母、数字、下划线、短横线或点号。");

        var term = ForbiddenTerms.FirstOrDefault(forbidden => normalized.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
        return term is null
            ? new(true, "用户名审核通过。")
            : new(false, $"用户名审核未通过：包含不允许的词语“{term}”。");
    }

    [GeneratedRegex(@"^[\p{L}\p{N}._-]+$")]
    private static partial Regex AllowedCharactersRegex();
}
