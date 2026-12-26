namespace CoopMarket.Api.Email;

internal static class ApiEmailExtensions
{
    public static IHostApplicationBuilder AddApiEmail(this IHostApplicationBuilder builder)
    {
        builder.Services.AddOptions<ApiEmailOptions>()
            .BindConfiguration(ApiEmailOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        builder.Services.AddSingleton<IApiEmailSender, SmtpApiEmailSender>();
        return builder;
    }
}
