using System.Text;
using System.Text.Encodings.Web;

namespace TicketUp.Notifications;

/// <summary>Builds a simple email. Everything added is escaped, so names can't break the page.</summary>
internal sealed class Letter(string subject)
{
    private readonly StringBuilder _html = new();

    public string Subject => subject;

    public Letter Say(string text)
    {
        _html.Append("<p style=\"margin:0 0 16px\">").Append(HtmlEncoder.Default.Encode(text)).Append("</p>");
        return this;
    }

    public Letter Button(string label, string url)
    {
        _html.Append("<p style=\"margin:24px 0\"><a href=\"").Append(HtmlEncoder.Default.Encode(url))
            .Append("\" style=\"background:#18181b;color:#fff;padding:10px 18px;border-radius:8px;text-decoration:none\">")
            .Append(HtmlEncoder.Default.Encode(label)).Append("</a></p>");
        return this;
    }

    public string ToHtml() => $"""
        <!doctype html><html><body style="margin:0;padding:24px;background:#f4f4f5;font-family:system-ui,sans-serif;color:#18181b">
        <div style="max-width:520px;margin:auto;background:#fff;border-radius:12px;padding:32px">
        <h1 style="font-size:20px;margin:0 0 16px">{HtmlEncoder.Default.Encode(subject)}</h1>
        {_html}
        <p style="margin:24px 0 0;color:#71717a;font-size:13px">TicketUp</p>
        </div></body></html>
        """;
}
