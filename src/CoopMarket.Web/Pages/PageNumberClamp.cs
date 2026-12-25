namespace CoopMarket.Web.Pages;

internal static class PageNumberClamp
{
    public const int LastPage = 1000;

    public static int Clamp(int pageNumber) => Math.Clamp(pageNumber, 1, LastPage);
}
