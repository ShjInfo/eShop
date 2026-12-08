namespace eShop.LifeTips;

public sealed record LifeTip(string Id, string Category, string Title, string Advice, string[] Steps, bool Published = true);
public sealed record LifeTipVisibility(bool Published);
