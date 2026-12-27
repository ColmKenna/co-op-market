using CoopMarket.Api.Email;
using MimeKit;

namespace CoopMarket.Api.UnitTests;

public sealed class SmtpApiEmailSenderTests
{
    private static readonly ApiEmailOptions Options = new() { FromAddress = "hello@market.example" };

    [Fact]
    public void Should_SendPlainText_When_NothingIsAttached()
    {
        using MimeMessage mail = SmtpApiEmailSender.Create(new ApiEmailMessage("bob@example.com", "Hi", "€5"), Options);
        Assert.Equal("€5", Assert.IsType<TextPart>(mail.Body).Text);
    }

    [Fact]
    public void Should_AttachAFile()
    {
        using MimeMessage mail = SmtpApiEmailSender.Create(
            new ApiEmailMessage("bob@example.com", "Hi", "€5", new ApiEmailAttachment("a.pdf", "application/pdf", [1, 2, 3])), Options);
        Assert.Equal("€5", mail.TextBody);
        var file = Assert.IsType<MimePart>(Assert.Single(mail.Attachments));
        Assert.Equal(("a.pdf", "application/pdf"), (file.FileName, file.ContentType.MimeType));
        using var content = new MemoryStream();
        file.Content!.DecodeTo(content);
        Assert.Equal([1, 2, 3], content.ToArray());
    }
}
