using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

[assembly: CommandClass(typeof(CadNesting.Commands))]

namespace CadNesting
{
    public class Commands
    {
        [CommandMethod("NESTPARTS")]
        public void NestParts()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            var selection = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n选择要排版的封闭多段线轮廓: " },
                new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "LWPOLYLINE") }));
            if (selection.Status != PromptStatus.OK) return;

            var types = new List<PartType>();
            using (var tr = doc.TransactionManager.StartTransaction())
            {
                foreach (var id in selection.Value.GetObjectIds())
                {
                    var pl = tr.GetObject(id, OpenMode.ForRead) as Polyline;
                    if (pl == null || !pl.Closed || pl.NumberOfVertices < 3)
                    {
                        ed.WriteMessage("\n已跳过非封闭或顶点不足的多段线。");
                        continue;
                    }
                    var polygon = Geometry.FromPolyline(pl);
                    if (polygon.Count < 3 || Math.Abs(Geometry.SignedArea(polygon)) < 1e-8)
                    {
                        ed.WriteMessage("\n已跳过面积为零的轮廓。");
                        continue;
                    }
                    var qty = AskInteger(ed, "\n此轮廓的排版数量", 1, 1, 100000);
                    if (qty == null) return;
                    types.Add(new PartType { Name = "零件" + (types.Count + 1), Polygon = polygon, Quantity = qty.Value });
                }
                tr.Commit();
            }
            if (types.Count == 0) { ed.WriteMessage("\n没有可排版的有效轮廓。"); return; }

            var width = AskPositive(ed, "\n成品板宽"); if (!width.HasValue) return;
            var height = AskPositive(ed, "\n成品板高"); if (!height.HasValue) return;
            var margin = AskNonNegative(ed, "\n板边距", 0); if (!margin.HasValue) return;
            var gap = AskNonNegative(ed, "\n零件间距", 0); if (!gap.HasValue) return;
            var mode = ed.GetKeywords(new PromptKeywordOptions("\n板材数量 [自动计算/手动指定] <自动计算>: ", "自动计算 手动指定") { AllowNone = true });
            if (mode.Status != PromptStatus.OK && mode.Status != PromptStatus.None) return;
            var fixedBoards = 0;
            if (mode.Status == PromptStatus.OK && mode.StringResult == "手动指定")
            {
                var n = AskInteger(ed, "\n可用板材数量", 1, 1, 10000);
                if (!n.HasValue) return;
                fixedBoards = n.Value;
            }
            var angleStep = AskPositive(ed, "\n旋转搜索步进角度（度，越小越精细）", 15); if (!angleStep.HasValue) return;
            if (angleStep.Value > 180) { ed.WriteMessage("\n角度步进不能大于 180 度。"); return; }
            var searchStep = AskPositive(ed, "\n位置搜索步长（越小越精细）", Math.Max(1, Math.Min(width.Value, height.Value) / 40.0));
            if (!searchStep.HasValue) return;

            var result = NestingEngine.Run(types, width.Value, height.Value, margin.Value, gap.Value,
                angleStep.Value, searchStep.Value, fixedBoards);
            WriteResult(doc, result, width.Value, height.Value, margin.Value);
            ed.WriteMessage("\n排版完成：{0} 张板，已排 {1}/{2} 件，利用率 {3:0.##}%。{4}",
                result.Boards.Count, result.Placements.Count, result.RequestedCount, result.Utilization * 100,
                result.UnplacedCount == 0 ? "" : " 未排入 " + result.UnplacedCount + " 件；请增加板材或调整参数。");
        }

        private static void WriteResult(Document doc, NestResult result, double width, double height, double margin)
        {
            using (var tr = doc.TransactionManager.StartTransaction())
            {
                var db = doc.Database;
                var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                EnsureLayer(tr, db, layers, "NEST_BOARD");
                EnsureLayer(tr, db, layers, "NEST_PARTS");
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var boardGap = Math.Max(100.0, width * 0.1);
                for (var i = 0; i < result.Boards.Count; i++)
                {
                    var ox = i * (width + boardGap);
                    var border = new Polyline(4);
                    border.AddVertexAt(0, new Point2d(ox, 0), 0, 0, 0);
                    border.AddVertexAt(1, new Point2d(ox + width, 0), 0, 0, 0);
                    border.AddVertexAt(2, new Point2d(ox + width, height), 0, 0, 0);
                    border.AddVertexAt(3, new Point2d(ox, height), 0, 0, 0);
                    border.Closed = true; border.Layer = "NEST_BOARD"; space.AppendEntity(border); tr.AddNewlyCreatedDBObject(border, true);
                    foreach (var placed in result.Boards[i])
                    {
                        var part = new Polyline(placed.Polygon.Count);
                        for (var v = 0; v < placed.Polygon.Count; v++)
                            part.AddVertexAt(v, new Point2d(ox + placed.Polygon[v].X, placed.Polygon[v].Y), 0, 0, 0);
                        part.Closed = true; part.Layer = "NEST_PARTS"; space.AppendEntity(part); tr.AddNewlyCreatedDBObject(part, true);
                    }
                }
                tr.Commit();
            }
        }

        private static void EnsureLayer(Transaction tr, Database db, LayerTable layers, string name)
        {
            if (layers.Has(name)) return;
            layers.UpgradeOpen();
            var layer = new LayerTableRecord { Name = name };
            layers.Add(layer); tr.AddNewlyCreatedDBObject(layer, true);
        }

        private static int? AskInteger(Editor ed, string label, int defaultValue, int min, int max)
        {
            var o = new PromptIntegerOptions(label + " <" + defaultValue + ">: ") { DefaultValue = defaultValue, UseDefaultValue = true, AllowNegative = false, AllowZero = false, LowerLimit = min, UpperLimit = max };
            var r = ed.GetInteger(o); return r.Status == PromptStatus.OK ? (int?)r.Value : r.Status == PromptStatus.None ? defaultValue : null;
        }
        private static double? AskPositive(Editor ed, string label, double defaultValue = 0)
        {
            var o = new PromptDoubleOptions(label + (defaultValue > 0 ? " <" + defaultValue.ToString("0.###") + ">" : "") + ": ") { AllowNegative = false, AllowZero = false };
            if (defaultValue > 0) { o.DefaultValue = defaultValue; o.UseDefaultValue = true; }
            var r = ed.GetDouble(o); return r.Status == PromptStatus.OK ? (double?)r.Value : r.Status == PromptStatus.None && defaultValue > 0 ? defaultValue : null;
        }
        private static double? AskNonNegative(Editor ed, string label, double defaultValue)
        {
            var o = new PromptDoubleOptions(label + " <" + defaultValue + ">: ") { AllowNegative = false, AllowZero = true, DefaultValue = defaultValue, UseDefaultValue = true };
            var r = ed.GetDouble(o); return r.Status == PromptStatus.OK ? (double?)r.Value : r.Status == PromptStatus.None ? defaultValue : null;
        }
    }

    internal sealed class PartType { public string Name; public List<Point2d> Polygon; public int Quantity; }
    internal sealed class PlacedPart { public List<Point2d> Polygon; public double Area; }
    internal sealed class NestResult
    {
        public readonly List<List<PlacedPart>> Boards = new List<List<PlacedPart>>();
        public int RequestedCount, UnplacedCount; public double Utilization;
        public List<PlacedPart> Placements { get { return Boards.SelectMany(x => x).ToList(); } }
    }

    internal static class NestingEngine
    {
        public static NestResult Run(List<PartType> types, double width, double height, double margin, double gap, double angleStep, double searchStep, int fixedBoards)
        {
            var items = new List<List<Point2d>>();
            foreach (var type in types) for (var i = 0; i < type.Quantity; i++) items.Add(type.Polygon);
            items = items.OrderByDescending(Geometry.Area).ToList();
            var result = new NestResult { RequestedCount = items.Count };
            if (fixedBoards > 0) for (var i = 0; i < fixedBoards; i++) result.Boards.Add(new List<PlacedPart>());
            else result.Boards.Add(new List<PlacedPart>());
            foreach (var item in items)
            {
                var placed = false;
                for (var b = 0; b < result.Boards.Count && !placed; b++)
                    placed = TryPlace(item, result.Boards[b], width, height, margin, gap, angleStep, searchStep);
                if (!placed && fixedBoards == 0)
                {
                    var newBoard = new List<PlacedPart>();
                    result.Boards.Add(newBoard);
                    placed = TryPlace(item, newBoard, width, height, margin, gap, angleStep, searchStep);
                }
                if (!placed) result.UnplacedCount++;
            }
            if (result.Boards.Count > 1 && result.Boards[result.Boards.Count - 1].Count == 0) result.Boards.RemoveAt(result.Boards.Count - 1);
            var boardArea = width * height * result.Boards.Count;
            result.Utilization = boardArea <= 0 ? 0 : result.Placements.Sum(p => p.Area) / boardArea;
            return result;
        }

        private static bool TryPlace(List<Point2d> source, List<PlacedPart> existing, double width, double height, double margin, double gap, double angleStep, double step)
        {
            for (double angle = 0; angle < 360 - 1e-8; angle += angleStep)
            {
                var rotated = Geometry.Normalize(Geometry.Rotate(source, angle * Math.PI / 180.0));
                var bounds = Geometry.Bounds(rotated);
                if (bounds.Width > width - 2 * margin + 1e-8 || bounds.Height > height - 2 * margin + 1e-8) continue;
                var maxX = width - margin - bounds.Width; var maxY = height - margin - bounds.Height;
                for (double y = margin; y <= maxY + 1e-8; y += step)
                    for (double x = margin; x <= maxX + 1e-8; x += step)
                    {
                        var candidate = Geometry.Translate(rotated, x - bounds.MinX, y - bounds.MinY);
                        if (existing.All(p => !Geometry.OverlapsOrTooClose(candidate, p.Polygon, gap)))
                        {
                            existing.Add(new PlacedPart { Polygon = candidate, Area = Geometry.Area(source) });
                            return true;
                        }
                    }
            }
            return false;
        }
    }

    internal struct Bounds2 { public double MinX, MinY, MaxX, MaxY; public double Width { get { return MaxX - MinX; } } public double Height { get { return MaxY - MinY; } } }
    internal static class Geometry
    {
        public static List<Point2d> FromPolyline(Polyline pl)
        {
            var pts = new List<Point2d>();
            for (var i = 0; i < pl.NumberOfVertices; i++)
            {
                var j = (i + 1) % pl.NumberOfVertices;
                var a = pl.GetPoint2dAt(i); var b = pl.GetPoint2dAt(j); var bulge = pl.Get bulgeAt(i);
                // A bulge describes the arc from this vertex to the next; approximate it with short chords.
                if (Math.Abs(bulge) < 1e-10) { pts.Add(a); continue; }
                var theta = 4 * Math.Atan(bulge); var chord = a.GetDistanceTo(b);
                var radius = chord / (2 * Math.Sin(Math.Abs(theta) / 2));
                var mid = new Point2d((a.X + b.X) / 2, (a.Y + b.Y) / 2);
                var dx = b.X - a.X; var dy = b.Y - a.Y;
                var offset = chord / (2 * Math.Tan(theta / 2));
                var cx = mid.X - dy / chord * offset; var cy = mid.Y + dx / chord * offset;
                var start = Math.Atan2(a.Y - cy, a.X - cx); var n = Math.Max(2, (int)Math.Ceiling(Math.Abs(theta) / (Math.PI / 36)));
                for (var k = 0; k < n; k++) { var t = start + theta * k / n; pts.Add(new Point2d(cx + radius * Math.Cos(t), cy + radius * Math.Sin(t))); }
            }
            return pts;
        }
        public static double SignedArea(IList<Point2d> p) { double a = 0; for (int i = 0; i < p.Count; i++) { var q = p[(i + 1) % p.Count]; a += p[i].X * q.Y - q.X * p[i].Y; } return a / 2; }
        public static double Area(IList<Point2d> p) { return Math.Abs(SignedArea(p)); }
        public static List<Point2d> Rotate(IList<Point2d> p, double a) { var c = Math.Cos(a); var s = Math.Sin(a); return p.Select(v => new Point2d(v.X * c - v.Y * s, v.X * s + v.Y * c)).ToList(); }
        public static List<Point2d> Translate(IList<Point2d> p, double x, double y) { return p.Select(v => new Point2d(v.X + x, v.Y + y)).ToList(); }
        public static Bounds2 Bounds(IList<Point2d> p) { return new Bounds2 { MinX = p.Min(v => v.X), MinY = p.Min(v => v.Y), MaxX = p.Max(v => v.X), MaxY = p.Max(v => v.Y) }; }
        public static List<Point2d> Normalize(IList<Point2d> p) { var b = Bounds(p); return Translate(p, -b.MinX, -b.MinY); }
        public static bool OverlapsOrTooClose(IList<Point2d> a, IList<Point2d> b, double gap)
        {
            for (int i = 0; i < a.Count; i++) for (int j = 0; j < b.Count; j++)
            {
                var a1 = a[i]; var a2 = a[(i + 1) % a.Count]; var b1 = b[j]; var b2 = b[(j + 1) % b.Count];
                if (SegmentsIntersect(a1, a2, b1, b2)) return true;
                if (gap > 0 && (SegmentDistance(a1, a2, b1, b2) < gap - 1e-7)) return true;
            }
            return PointInPolygon(a[0], b) || PointInPolygon(b[0], a);
        }
        private static bool PointInPolygon(Point2d p, IList<Point2d> poly) { bool inside = false; for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++) { if (((poly[i].Y > p.Y) != (poly[j].Y > p.Y)) && p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X) inside = !inside; } return inside; }
        private static bool SegmentsIntersect(Point2d a, Point2d b, Point2d c, Point2d d)
        {
            var o1 = Orient(a, b, c); var o2 = Orient(a, b, d); var o3 = Orient(c, d, a); var o4 = Orient(c, d, b);
            return o1 * o2 < -1e-12 && o3 * o4 < -1e-12 || (Math.Abs(o1) < 1e-10 && OnSegment(a, b, c)) || (Math.Abs(o2) < 1e-10 && OnSegment(a, b, d)) || (Math.Abs(o3) < 1e-10 && OnSegment(c, d, a)) || (Math.Abs(o4) < 1e-10 && OnSegment(c, d, b));
        }
        private static double Orient(Point2d a, Point2d b, Point2d c) { return (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X); }
        private static bool OnSegment(Point2d a, Point2d b, Point2d p) { return p.X >= Math.Min(a.X, b.X) - 1e-9 && p.X <= Math.Max(a.X, b.X) + 1e-9 && p.Y >= Math.Min(a.Y, b.Y) - 1e-9 && p.Y <= Math.Max(a.Y, b.Y) + 1e-9; }
        private static double SegmentDistance(Point2d a, Point2d b, Point2d c, Point2d d) { return Math.Min(Math.Min(PointSegment(a, c, d), PointSegment(b, c, d)), Math.Min(PointSegment(c, a, b), PointSegment(d, a, b))); }
        private static double PointSegment(Point2d p, Point2d a, Point2d b) { var dx = b.X - a.X; var dy = b.Y - a.Y; var len = dx * dx + dy * dy; if (len < 1e-18) return p.GetDistanceTo(a); var t = Math.Max(0, Math.Min(1, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len)); return p.GetDistanceTo(new Point2d(a.X + t * dx, a.Y + t * dy)); }
    }
}
