using NotificationSystem.Application.Common;
using NotificationSystem.Application.Templates;
using NotificationSystem.Domain.Configuration;

namespace NotificationSystem.UnitTests;

public sealed class TemplateTests
{
    private static readonly Dictionary<string, string> Values = new() { ["SenderName"] = "Michael", ["PostTitle"] = "Distributed Systems" };

    [Fact]
    public void Placeholders_are_replaced()
    {
        var rendered = TemplateEngine.Render(TestData.Template(required: ["SenderName", "PostTitle"]), Values);

        Assert.Equal("New comment", rendered.Title);
        Assert.Equal("Michael commented on your post: Distributed Systems", rendered.Body);
    }

    [Fact]
    public void A_missing_or_blank_placeholder_is_rejected()
    {
        var error = Assert.Throws<RequestValidationException>(() => TemplateEngine.Render(
            TestData.Template(required: ["SenderName", "PostTitle"]), new Dictionary<string, string> { ["SenderName"] = " " }));

        var message = Assert.Single(error.Errors["placeholders"]);
        Assert.Contains("PostTitle, SenderName", message);
    }

    [Fact]
    public void A_placeholder_used_in_the_text_is_required_even_if_it_was_not_declared() =>
        Assert.Equal(["PostTitle", "SenderName"], TemplateEngine.FindMissing(TestData.Template(), new Dictionary<string, string>()));

    [Fact]
    public void Values_are_inserted_literally_and_never_evaluated()
    {
        var rendered = TemplateEngine.Render(TestData.Template(), new Dictionary<string, string>
        {
            ["SenderName"] = "{PostTitle}",
            ["PostTitle"] = "$1 ${x} {{7*7}} <script>alert(1)</script>",
        });

        Assert.Equal("{PostTitle} commented on your post: $1 ${x} {{7*7}} <script>alert(1)</script>", rendered.Body);
    }

    [Fact]
    public void Extra_values_are_ignored() =>
        TemplateEngine.Render(TestData.Template(), new Dictionary<string, string>(Values) { ["Unused"] = "x" });

    [Fact]
    public void Text_that_becomes_too_long_is_rejected() => Assert.Throws<RequestValidationException>(() => TemplateEngine.Render(
        TestData.Template(title: "{PostTitle}", body: "x"), new Dictionary<string, string> { ["PostTitle"] = new('x', 201) }));

    [Theory]
    [InlineData("ar-EG", "ar")]
    [InlineData("AR", "ar")]
    [InlineData("fr", "en")]
    [InlineData(null, "en")]
    public void The_best_available_language_is_used(string? requested, string expected)
    {
        NotificationTemplate[] templates = [TestData.Template(language: "en"), TestData.Template(language: "ar")];

        Assert.Equal(expected, TemplateResolver.Resolve(templates, NotificationChannel.SignalR, requested).Language);
    }

    [Fact]
    public void Inactive_templates_and_other_channels_are_ignored()
    {
        var retired = TestData.Template();
        retired.SetActive(false, TestData.Now);

        Assert.Throws<RequestValidationException>(() => TemplateResolver.Resolve(
            [retired, TestData.Template(NotificationChannel.FCM)], NotificationChannel.SignalR, "en"));
    }
}
