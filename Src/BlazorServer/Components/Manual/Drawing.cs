using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Dilan.GrpcServiceDiscovery.BlazorServer.Components.Manual
{
    /// <summary>
    /// Pieces of the manual pictures. They are SVG elements colored by the style sheet, so they follow the
    /// light and dark themes. Kind is empty or one of: accent, ok, warn, bad, off.
    /// </summary>
    public abstract class Drawing : ComponentBase
    {
        /// <summary>
        /// Color of the piece.
        /// </summary>
        [Parameter]
        public string Kind { get; set; } = string.Empty;

        /// <summary>
        /// Writes a text. In a razor file the svg text element would be taken as the razor one.
        /// </summary>
        protected static void AddText(RenderTreeBuilder builder, double x, double y, string text, string css, string anchor = "middle")
        {
            builder.OpenElement(0, "text");
            builder.AddAttribute(1, "x", Number(x));
            builder.AddAttribute(2, "y", Number(y));
            builder.AddAttribute(3, "text-anchor", anchor);
            builder.AddAttribute(4, "class", css);
            builder.AddContent(5, text);
            builder.CloseElement();
        }

        /// <summary>
        /// SVG numbers always use a point, whatever the language of the server.
        /// </summary>
        protected static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A text alone.
    /// </summary>
    public sealed class Label : Drawing
    {
        [Parameter] public double X { get; set; }

        [Parameter] public double Y { get; set; }

        [Parameter, EditorRequired] public string Text { get; set; } = string.Empty;

        /// <summary>
        /// start, middle or end.
        /// </summary>
        [Parameter] public string Anchor { get; set; } = "middle";

        protected override void BuildRenderTree(RenderTreeBuilder builder) =>
            AddText(builder, X, Y, Text, "pic-note " + Kind, Anchor);
    }

    /// <summary>
    /// A program or machine: a rectangle with a name and an optional second line.
    /// </summary>
    public sealed class Box : Drawing
    {
        [Parameter] public double X { get; set; }

        [Parameter] public double Y { get; set; }

        [Parameter] public double W { get; set; } = 84;

        [Parameter] public double H { get; set; } = 38;

        [Parameter, EditorRequired] public string Text { get; set; } = string.Empty;

        [Parameter] public string? Note { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "rect");
            builder.AddAttribute(1, "x", Number(X));
            builder.AddAttribute(2, "y", Number(Y));
            builder.AddAttribute(3, "width", Number(W));
            builder.AddAttribute(4, "height", Number(H));
            builder.AddAttribute(5, "rx", "7");
            builder.AddAttribute(6, "class", "pic-box " + Kind);
            builder.CloseElement();

            var center = Y + H / 2;
            builder.OpenRegion(7);
            AddText(builder, X + W / 2, Note is null ? center + 4 : center - 2, Text, "pic-name " + Kind);
            builder.CloseRegion();

            if (Note is not null)
            {
                builder.OpenRegion(8);
                AddText(builder, X + W / 2, center + 12, Note, "pic-note " + Kind);
                builder.CloseRegion();
            }
        }
    }

    /// <summary>
    /// A call from one point to another, with an optional text over its center.
    /// </summary>
    public sealed class Arrow : Drawing
    {
        [Parameter] public double X1 { get; set; }

        [Parameter] public double Y1 { get; set; }

        [Parameter] public double X2 { get; set; }

        [Parameter] public double Y2 { get; set; }

        [Parameter] public double Width { get; set; } = 1.8;

        [Parameter] public bool Dashed { get; set; }

        /// <summary>
        /// Draws a cross at the end instead of the head: the call does not arrive.
        /// </summary>
        [Parameter] public bool Blocked { get; set; }

        [Parameter] public string? Text { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            var length = Math.Max(1, Math.Sqrt((X2 - X1) * (X2 - X1) + (Y2 - Y1) * (Y2 - Y1)));
            var (dx, dy) = ((X2 - X1) / length, (Y2 - Y1) / length);

            // The line ends inside the head, otherwise a thick line would cover the tip.
            const double head = 8;
            var (endX, endY) = (X2 - dx * head, Y2 - dy * head);

            builder.OpenElement(0, "path");
            builder.AddAttribute(1, "class", $"pic-line {Kind}{(Dashed ? " dashed" : string.Empty)}");
            builder.AddAttribute(2, "stroke-width", Number(Width));
            builder.AddAttribute(3, "d", $"M{Number(X1)} {Number(Y1)}L{Number(endX)} {Number(endY)}");
            builder.CloseElement();

            builder.OpenElement(4, "path");

            if (Blocked)
            {
                builder.AddAttribute(5, "class", "pic-line bad");
                builder.AddAttribute(6, "stroke-width", "2.6");
                builder.AddAttribute(7, "d", $"M{Number(endX - 6)} {Number(endY - 6)}l12 12m0 -12l-12 12");
            }
            else
            {
                var half = 4 + Width / 2;
                builder.AddAttribute(5, "class", "pic-head " + Kind);
                builder.AddAttribute(7, "d",
                    $"M{Number(X2)} {Number(Y2)}L{Number(endX - dy * half)} {Number(endY + dx * half)}L{Number(endX + dy * half)} {Number(endY - dx * half)}Z");
            }

            builder.CloseElement();

            if (Text is not null)
            {
                builder.OpenRegion(8);
                AddText(builder, (X1 + X2) / 2, (Y1 + Y2) / 2 - 7, Text, "pic-note " + Kind);
                builder.CloseRegion();
            }
        }
    }
}
