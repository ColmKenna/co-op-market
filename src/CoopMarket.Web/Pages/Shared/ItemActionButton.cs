namespace CoopMarket.Web.Pages.Shared;

/// <summary>Submit button with spoken context identifying the item it changes.</summary>
public sealed record ItemActionButton(string Label, string Context, string Name, string Value);
