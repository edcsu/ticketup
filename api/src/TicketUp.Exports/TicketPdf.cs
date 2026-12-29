using System.Drawing;
using NetPdf.Fluent;
using NetPdf.Layout;

namespace TicketUp.Exports;

public sealed record PdfTicket(string EventName, string When, string Venue, string TypeName, string HolderName, string OrderReference, string Code);

/// <summary>Printable tickets, one per page, with the same QR as in the app.</summary>
public static class TicketPdf
{
    private static readonly Color Muted = Color.FromArgb(100, 116, 139);

    public static byte[] Write(IReadOnlyList<PdfTicket> tickets) => Document.Create(doc =>
    {
        foreach (var ticket in tickets)
        {
            doc.Page(page =>
            {
                page.Size(PageSizes.A5.Width, PageSizes.A5.Height).Margin(32);
                page.Content(content => content.Column(c =>
                {
                    c.Spacing(6);
                    c.Item().Text(ticket.EventName, new TextStyle { FontSize = 20, Bold = true });
                    c.Item().Text(ticket.When, new TextStyle { FontSize = 12 });
                    c.Item().Text(ticket.Venue, new TextStyle { FontSize = 12 });
                    c.Item().Height(8);
                    c.Item().AlignCenter().Width(210).Height(210).QrCode(ticket.Code, 512);
                    c.Item().AlignCenter().Text(Spaced(ticket.Code), new TextStyle { FontSize = 14, Bold = true });
                    c.Item().Height(8);
                    c.Item().Text($"{ticket.TypeName} for {ticket.HolderName}", new TextStyle { FontSize = 12, Bold = true });
                    c.Item().Text($"Order {ticket.OrderReference}. Show this code at the gate. It works once, so don't share it.", new TextStyle { FontSize = 9, Color = Muted });
                }));
            });
        }
    }).ToBytes();

    /// <summary>Groups of four are easier to read aloud.</summary>
    private static string Spaced(string code) => string.Join(" ", code.Chunk(4).Select(c => new string(c)));
}
