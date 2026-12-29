namespace uNote;

internal sealed partial class HtmlView
{
    private sealed partial class Engine
    {
        /// <summary>A frame of a sequence diagram (loop, alt, ...) while it is laid out.</summary>
        private sealed class SequenceFrame
        {
            public string Kind = "";
            public Label? KindLabel, Text;
            public float Top, Bottom, TabWidth, TabHeight;
            public float MinX = float.MaxValue, MaxX = float.MinValue;
            public readonly List<float> Dividers = [];
            public int Order;
        }

        /// <summary>Draws the sequence diagram that the text describes. False if it is not one.</summary>
        private bool Sequence(HtmlNode node, string source, int x, int width, Style style)
        {
            SequenceDiagram? diagram = Mermaid.ParseSequence(source);
            if (diagram is null)
                return false;

            Style look = style with
            {
                Size = 14f, Weight = 400, Italic = false, Mono = false, Underline = false, Strike = false,
                Color = colors.Text, Back = Color.Empty, Href = null, Shift = 0,
            };
            bool free = width >= Huge / 2 || !view.FitDiagrams;
            float s = scale;
            (float Width, float Height, Action<int, int> Draw) made;
            for (int pass = 0; ; pass++)
            {
                made = LayoutSequence(diagram, look, s);
                // Too wide for the page: once more, smaller, but not so small that it cannot be read.
                if (free || made.Width <= width || pass == 2 || s <= scale * 0.6f)
                    break;
                s = Math.Max(scale * 0.6f, s * width / made.Width * 0.97f);
            }

            Start(0);
            Anchor(node);
            int chartWidth = (int)MathF.Ceiling(made.Width), chartHeight = (int)MathF.Ceiling(made.Height);
            int left = x + (free || chartWidth >= width ? 0 : (width - chartWidth) / 2), top = _y;
            made.Draw(left, top);

            _y = top + chartHeight;
            _collapsing = false;
            Sink.MaxRight = Math.Max(Sink.MaxRight, left + chartWidth);
            Sink.MinRight = Math.Max(Sink.MinRight, x + (free ? chartWidth : Math.Min(chartWidth, Px(160))));
            End(Px(style.Size));
            return true;
        }

        /// <summary>
        /// Places all of a sequence diagram for one scale. Returns its size, and what puts it out with its
        /// left top corner at a point.
        /// </summary>
        private (float Width, float Height, Action<int, int> Draw) LayoutSequence(SequenceDiagram diagram, Style look, float s)
        {
            List<SequenceActor> actors = diagram.Actors;
            int count = actors.Count;
            float stroke = Math.Max(1, 1.2f * s);
            float head = 9 * s;
            Style bold = look with { Weight = 600, Size = 12f };

            // Where it is put, set when it is drawn: all below is placed from the first lifeline and the top.
            int ox = 0, oy = 0;
            float minX = float.MaxValue, maxX = float.MinValue;
            var frames = new List<(int Order, Action Draw)>();
            var lifelines = new List<Action>();
            var bars = new List<Action>();
            var content = new List<Action>();
            var heads = new List<Action>();
            var feet = new List<Action>();

            Rectangle Box(float l, float t, float r, float b) => Rectangle.FromLTRB(
                ox + (int)MathF.Round(l), oy + (int)MathF.Round(t), ox + (int)MathF.Round(r), oy + (int)MathF.Round(b));

            void Line(PointF[] way, Color color, float thick, bool dashed = false, FlowEnd start = FlowEnd.None, FlowEnd end = FlowEnd.None)
            {
                float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
                foreach (PointF point in way)
                {
                    (l, t) = (Math.Min(l, point.X), Math.Min(t, point.Y));
                    (r, b) = (Math.Max(r, point.X), Math.Max(b, point.Y));
                }
                int room = (int)MathF.Ceiling(head + 2 * thick) + 1;
                var bounds = Rectangle.FromLTRB(ox + (int)MathF.Floor(l) - room, oy + (int)MathF.Floor(t) - room,
                    ox + (int)MathF.Ceiling(r) + room, oy + (int)MathF.Ceiling(b) + room);
                Shape line = Add(ShapeKind.Line, bounds, color);
                line.Points = [.. way.Select(point => new PointF(ox + point.X - bounds.X, oy + point.Y - bounds.Y))];
                line.Stroke = thick;
                line.Dashed = dashed;
                (line.StartMark, line.EndMark, line.Head) = (start, end, head);
            }

            void Text(Label label, float centerX, float top) => PutLabel(label, ox + centerX, oy + top, colors.Text);

            // ---- the participants: how wide each is, and how far their lifelines are apart
            var names = new Label?[count];
            var widths = new float[count];
            float figure = 40 * s, headHeight = 36 * s;
            for (int i = 0; i < count; i++)
            {
                names[i] = MakeLabel(actors[i].Text.Length > 0 ? actors[i].Text : actors[i].Id, look, s);
                int labelWidth = names[i]?.Width ?? 0, labelHeight = names[i]?.Height ?? 0;
                widths[i] = actors[i].IsPerson ? Math.Max(labelWidth, 30 * s) : Math.Max(labelWidth + 24 * s, 70 * s);
                headHeight = Math.Max(headHeight, actors[i].IsPerson ? figure + 4 * s + labelHeight : labelHeight + 16 * s);
            }

            var texts = new Label?[diagram.Steps.Count];
            var gaps = new float[Math.Max(0, count - 1)];
            for (int i = 0; i < gaps.Length; i++)
                gaps[i] = Math.Max(100 * s, (widths[i] + widths[i + 1]) / 2 + 24 * s);

            void Need(int from, int to, float room)
            {
                // Beside the first or the last there is room as it is.
                (from, to) = (Math.Max(from, 0), Math.Min(to, gaps.Length));
                if (to <= from)
                    return;
                float has = 0;
                for (int i = from; i < to; i++)
                    has += gaps[i];
                if (has >= room)
                    return;
                for (int i = from; i < to; i++)
                    gaps[i] += (room - has) / (to - from);
            }

            float loop = 34 * s;
            for (int i = 0; i < diagram.Steps.Count; i++)
            {
                SequenceStep step = diagram.Steps[i];
                if (step.Kind is not (SequenceKind.Message or SequenceKind.Note))
                    continue;
                Label? label = texts[i] = step.Text.Length > 0 ? MakeLabel(step.Text, look, s) : null;
                int labelWidth = label?.Width ?? 0;
                int a = step.From!.Index, b = step.To!.Index;
                if (step.Kind == SequenceKind.Message)
                {
                    if (a == b)
                        Need(a, a + 1, loop + labelWidth + 24 * s);
                    else
                        Need(Math.Min(a, b), Math.Max(a, b), labelWidth + 28 * s);
                }
                else if (step.Side > 0)
                    Need(a, a + 1, labelWidth + 20 * s + 32 * s);
                else if (step.Side < 0)
                    Need(a - 1, a, labelWidth + 20 * s + 32 * s);
                else if (a == b)
                {
                    Need(a - 1, a, (labelWidth + 20 * s) / 2 + 14 * s);
                    Need(a, a + 1, (labelWidth + 20 * s) / 2 + 14 * s);
                }
                else
                    Need(a, b, labelWidth + 20 * s - 40 * s);
            }

            var centers = new float[count];
            for (int i = 1; i < count; i++)
                centers[i] = centers[i - 1] + gaps[i - 1];

            // ---- from the top down
            var open = new Stack<SequenceFrame>();
            var active = new Stack<float>[count];
            for (int i = 0; i < count; i++)
                active[i] = new Stack<float>();
            int frameCount = 0;
            float y = headHeight;

            void Extend(float l, float r)
            {
                (minX, maxX) = (Math.Min(minX, l), Math.Max(maxX, r));
                if (open.Count > 0)
                    (open.Peek().MinX, open.Peek().MaxX) = (Math.Min(open.Peek().MinX, l), Math.Max(open.Peek().MaxX, r));
            }

            // The edges of the bar of the innermost activation, counted from the lifeline.
            float Right(int actor) => active[actor].Count == 0 ? 0 : 5 * s + (active[actor].Count - 1) * 4 * s;
            float Left(int actor) => active[actor].Count == 0 ? 0 : 5 * s - (active[actor].Count - 1) * 4 * s;

            void EndBar(int actor, float bottom)
            {
                if (active[actor].Count == 0)
                    return;
                float top = active[actor].Pop();
                float l = centers[actor] - 5 * s + active[actor].Count * 4 * s;
                float b = Math.Max(bottom, top + 6 * s);
                bars.Add(() => Add(ShapeKind.Frame, Box(l, top, l + 10 * s, b), colors.NodeBack, colors.NodeBorder).Stroke = Math.Max(1, s));
            }

            for (int i = 0; i < diagram.Steps.Count; i++)
            {
                SequenceStep step = diagram.Steps[i];
                Label? label = texts[i];
                switch (step.Kind)
                {
                    case SequenceKind.Message when step.From == step.To:
                    {
                        int a = step.From!.Index;
                        y += 10 * s;
                        float height = Math.Max(22 * s, (label?.Height ?? 0) + 4 * s);
                        float from = centers[a] + Right(a), top = y, bottom = y + height;
                        if (step.Deactivates)
                            EndBar(a, bottom);
                        if (step.Activates)
                            active[a].Push(bottom);
                        float to = centers[a] + Right(a);
                        bool dotted = step.Dotted;
                        (FlowEnd start, FlowEnd end) = (step.Start, step.End);
                        content.Add(() => Line(
                            [new PointF(from, top), new PointF(from + loop, top), new PointF(from + loop, bottom), new PointF(to, bottom)],
                            colors.Edge, stroke, dotted, start, end));
                        float right = from + loop;
                        if (label is not null)
                        {
                            float textLeft = from + loop + 8 * s;
                            content.Add(() => Text(label, textLeft + label.Width / 2f, top + (height - label.Height) / 2));
                            right = textLeft + label.Width;
                        }
                        Extend(centers[a], right);
                        y = bottom + 8 * s;
                        break;
                    }

                    case SequenceKind.Message:
                    {
                        int a = step.From!.Index, b = step.To!.Index;
                        bool forward = centers[b] > centers[a];
                        y += 10 * s;
                        float textTop = y;
                        y += label is not null ? label.Height + 2 * s : 6 * s;
                        float at = y;
                        float from = centers[a] + (forward ? Right(a) : -Left(a));
                        if (step.Deactivates)
                            EndBar(a, at);
                        if (step.Activates)
                            active[b].Push(at);
                        float to = centers[b] + (forward ? -Left(b) : Right(b));
                        bool dotted = step.Dotted;
                        (FlowEnd start, FlowEnd end) = (step.Start, step.End);
                        float middle = (from + to) / 2;
                        if (label is not null)
                            content.Add(() => Text(label, middle, textTop));
                        content.Add(() => Line([new PointF(from, at), new PointF(to, at)], colors.Edge, stroke, dotted, start, end));
                        float half = (label?.Width ?? 0) / 2f;
                        Extend(Math.Min(Math.Min(from, to), middle - half), Math.Max(Math.Max(from, to), middle + half));
                        y += 8 * s;
                        break;
                    }

                    case SequenceKind.Note:
                    {
                        int a = step.From!.Index, b = step.To!.Index;
                        y += 8 * s;
                        float noteWidth = (label?.Width ?? 0) + 20 * s, height = (label?.Height ?? Px(look.Size)) + 12 * s;
                        float l, r;
                        if (step.Side > 0)
                            (l, r) = (centers[a] + 12 * s, centers[a] + 12 * s + noteWidth);
                        else if (step.Side < 0)
                            (l, r) = (centers[a] - 12 * s - noteWidth, centers[a] - 12 * s);
                        else
                        {
                            (l, r) = (centers[a] - 20 * s, centers[b] + 20 * s);
                            if (r - l < noteWidth)
                                (l, r) = ((l + r - noteWidth) / 2, (l + r + noteWidth) / 2);
                        }
                        float top = y;
                        content.Add(() =>
                        {
                            Add(ShapeKind.Frame, Box(l, top, r, top + height), colors.NoteBack, colors.NoteBorder).Stroke = Math.Max(1, s);
                            if (label is not null)
                                Text(label, (l + r) / 2, top + 6 * s);
                        });
                        Extend(l, r);
                        y += height + 6 * s;
                        break;
                    }

                    case SequenceKind.Open:
                    {
                        y += 10 * s;
                        var frame = new SequenceFrame { Kind = step.Text, Top = y, Order = frameCount++ };
                        if (frame.Kind != "rect")
                        {
                            frame.KindLabel = MakeLabel(frame.Kind, bold, s);
                            frame.Text = step.Label.Length > 0 ? MakeLabel("[" + step.Label + "]", look, s) : null;
                            frame.TabWidth = (frame.KindLabel?.Width ?? 0) + 14 * s;
                            frame.TabHeight = Math.Max(frame.KindLabel?.Height ?? 0, frame.Text?.Height ?? 0) + 4 * s;
                            content.Add(() =>
                            {
                                if (frame.KindLabel is { } kind)
                                    Text(kind, frame.MinX + frame.TabWidth / 2, frame.Top + (frame.TabHeight - kind.Height) / 2);
                                if (frame.Text is { } text)
                                    Text(text, frame.MinX + frame.TabWidth + 8 * s + text.Width / 2f, frame.Top + (frame.TabHeight - text.Height) / 2);
                            });
                            y += frame.TabHeight;
                        }
                        y += 2 * s;
                        open.Push(frame);
                        break;
                    }

                    case SequenceKind.Divide when open.Count > 0:
                    {
                        SequenceFrame frame = open.Peek();
                        y += 8 * s;
                        frame.Dividers.Add(y);
                        if (step.Label.Length > 0 && MakeLabel("[" + step.Label + "]", look, s) is { } text)
                        {
                            float top = y + 3 * s;
                            content.Add(() => Text(text, frame.MinX + 10 * s + text.Width / 2f, top));
                            // Wide enough for the text, whatever else is in the frame.
                            frame.TabWidth = Math.Max(frame.TabWidth, text.Width + 12 * s - (frame.Text?.Width ?? 0) - 8 * s);
                            y += text.Height + 3 * s;
                        }
                        y += 2 * s;
                        break;
                    }

                    case SequenceKind.Close when open.Count > 0:
                    {
                        SequenceFrame frame = open.Pop();
                        y += 8 * s;
                        frame.Bottom = y;
                        if (frame.MinX > frame.MaxX)
                            (frame.MinX, frame.MaxX) = (centers[0] - 40 * s, centers[^1] + 40 * s);
                        (frame.MinX, frame.MaxX) = (frame.MinX - 14 * s, frame.MaxX + 14 * s);
                        frame.MaxX = Math.Max(frame.MaxX, frame.MinX + frame.TabWidth + 8 * s + (frame.Text?.Width ?? 0) + 10 * s);
                        frames.Add((frame.Order, () =>
                        {
                            if (frame.Kind == "rect")
                            {
                                Add(ShapeKind.Fill, Box(frame.MinX, frame.Top, frame.MaxX, frame.Bottom), colors.GroupBack);
                                return;
                            }
                            Add(ShapeKind.Frame, Box(frame.MinX, frame.Top, frame.MaxX, frame.Bottom), Color.Transparent, colors.GroupBorder)
                                .Stroke = Math.Max(1, s);
                            foreach (float divider in frame.Dividers)
                                Line([new PointF(frame.MinX, divider), new PointF(frame.MaxX, divider)], colors.GroupBorder, Math.Max(1, s), dashed: true);
                            if (frame.KindLabel is not null)
                                Add(ShapeKind.Frame, Box(frame.MinX, frame.Top, frame.MinX + frame.TabWidth, frame.Top + frame.TabHeight),
                                    colors.NodeBack, colors.GroupBorder).Stroke = Math.Max(1, s);
                        }));
                        Extend(frame.MinX, frame.MaxX);
                        y += 6 * s;
                        break;
                    }

                    case SequenceKind.Activate:
                        active[step.From!.Index].Push(y);
                        break;

                    case SequenceKind.Deactivate:
                        EndBar(step.From!.Index, y);
                        break;
                }
            }

            y += 12 * s;
            for (int i = 0; i < count; i++)
            {
                while (active[i].Count > 0)
                    EndBar(i, y);
            }
            float bottomY = y;

            // ---- the participants, above and below, and their lifelines
            for (int i = 0; i < count; i++)
            {
                float center = centers[i], half = widths[i] / 2;
                Label? name = names[i];
                bool person = actors[i].IsPerson;
                Extend(center - half, center + half);
                lifelines.Add(() => Line([new PointF(center, headHeight), new PointF(center, bottomY)], colors.GroupBorder, Math.Max(1, s)));

                void Put(float top)
                {
                    if (!person)
                    {
                        Add(ShapeKind.Frame, Box(center - half, top, center + half, top + headHeight), colors.NodeBack, colors.NodeBorder).Stroke = stroke;
                        if (name is not null)
                            Text(name, center, top + (headHeight - name.Height) / 2);
                        return;
                    }
                    // A figure: head, body, arms and legs, with the name under it.
                    float radius = 6 * s, neck = top + 2 * radius + 1 * s, hip = top + figure * 0.68f, foot = top + figure;
                    Add(ShapeKind.Ellipse, Box(center - radius, top + 1 * s, center + radius, top + 1 * s + 2 * radius), colors.NodeBack, colors.NodeBorder)
                        .Stroke = stroke;
                    Line([new PointF(center, neck), new PointF(center, hip)], colors.NodeBorder, stroke);
                    Line([new PointF(center - 11 * s, neck + 6 * s), new PointF(center + 11 * s, neck + 6 * s)], colors.NodeBorder, stroke);
                    Line([new PointF(center, hip), new PointF(center - 9 * s, foot)], colors.NodeBorder, stroke);
                    Line([new PointF(center, hip), new PointF(center + 9 * s, foot)], colors.NodeBorder, stroke);
                    if (name is not null)
                        Text(name, center, top + figure + 4 * s);
                }
                heads.Add(() => Put(0));
                feet.Add(() => Put(bottomY));
            }

            float margin = 4 * s;
            float totalWidth = maxX - minX + 2 * margin, totalHeight = bottomY + headHeight + margin;
            float shift = margin - minX;
            frames.Sort((a, b) => a.Order.CompareTo(b.Order));
            return (totalWidth, totalHeight, (left, top) =>
            {
                (ox, oy) = (left + (int)MathF.Round(shift), top);
                heads.ForEach(draw => draw());
                lifelines.ForEach(draw => draw());
                // Over the lifelines: the corner that says what a frame is.
                frames.ForEach(frame => frame.Draw());
                bars.ForEach(draw => draw());
                content.ForEach(draw => draw());
                feet.ForEach(draw => draw());
            });
        }
    }
}
