using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using OCC.Core.BRep;
using OCC.Core.BRepBuilderAPI;
using OCC.Core.BRepMesh;
using OCC.Core.BRepOffsetAPI;
using OCC.Core.gp;
using OCC.Core.Poly;
using OCC.Core.TopAbs;
using OCC.Core.TopExp;
using OCC.Core.TopLoc;
using OCC.Core.TopoDS;

namespace NetOccProto
{
    internal class Section
    {
        public string Kind;
        public int Level;
        public int LineNo;
        public int GroupNo;
        public List<gp_Pnt> Pts = new List<gp_Pnt>();
        public List<double> Sta = new List<double>();

        public string Name { get { return string.Format("{0}{1}", Kind, Level > 0 ? "L" + Level : ""); } }

        public Section Clip(double s0, double s1)
        {
            Section r = new Section { Kind = Kind, Level = Level, LineNo = LineNo, GroupNo = GroupNo };
            for (int i = 0; i < Pts.Count; i++)
            {
                if (Sta[i] >= s0 && Sta[i] <= s1) { r.Pts.Add(Pts[i]); r.Sta.Add(Sta[i]); }
            }
            r.Pts.Insert(0, PointAt(s0));
            r.Sta.Insert(0, s0);
            r.Pts.Add(PointAt(s1));
            r.Sta.Add(s1);
            return r;
        }

        // 按同一组桩号重新取样，保证逐带蒙皮时两侧点一一对应同一断面
        public Section Resample(List<double> stations)
        {
            Section r = new Section { Kind = Kind, Level = Level, LineNo = LineNo, GroupNo = GroupNo };
            foreach (double s in stations) { r.Pts.Add(PointAt(s)); r.Sta.Add(s); }
            return r;
        }

        public static List<double> StationGrid(Section a, Section b, double step)
        {
            double lo = Math.Max(a.Sta.First(), b.Sta.First());
            double hi = Math.Min(a.Sta.Last(), b.Sta.Last());
            if (hi - lo < 0.02) return new List<double>();
            List<double> grid = new List<double> { lo, hi };
            foreach (double s in a.Sta.Concat(b.Sta)) if (s > lo + 0.02 && s < hi - 0.02) grid.Add(s);
            grid = grid.OrderBy(s => s).ToList();
            List<double> dense = new List<double> { grid[0] };
            for (int i = 1; i < grid.Count; i++)
            {
                double gap = grid[i] - grid[i - 1];
                int n = Math.Max(1, (int)Math.Ceiling(gap / step));
                for (int k = 1; k <= n; k++) dense.Add(grid[i - 1] + gap * k / n);
            }
            return dense;
        }

        private gp_Pnt PointAt(double s)
        {
            if (s <= Sta[0]) return Pts[0];
            if (s >= Sta[Sta.Count - 1]) return Pts[Pts.Count - 1];
            for (int i = 0; i < Sta.Count - 1; i++)
            {
                if (s <= Sta[i + 1])
                {
                    double t = (s - Sta[i]) / (Sta[i + 1] - Sta[i]);
                    return new gp_Pnt(
                        Pts[i].X() + (Pts[i + 1].X() - Pts[i].X()) * t,
                        Pts[i].Y() + (Pts[i + 1].Y() - Pts[i].Y()) * t,
                        Pts[i].Z() + (Pts[i + 1].Z() - Pts[i].Z()) * t);
                }
            }
            return Pts[Pts.Count - 1];
        }
    }

    internal class BandStat
    {
        public string Name;
        public int Tris;
        public double Area;
        public double Ratio;
        public double RatioLo;
        public double RatioHi;
        public double Expect;
        public double Wall;
        public double Degenerate;
        public double NodeDist;
    }

    internal static class Program
    {
        private static readonly CultureInfo CI = CultureInfo.InvariantCulture;

        private static int Main(string[] args)
        {
            try { return Run(args); }
            catch (Exception ex) { DumpError(ex, 0); return 1; }
        }

        private static void DumpError(Exception ex, int depth)
        {
            Console.WriteLine("{0}{1}: {2}", new string(' ', depth * 2), ex.GetType().FullName, ex.Message);
            if (ex.InnerException != null && depth < 6) DumpError(ex.InnerException, depth + 1);
        }

        private static int Run(string[] args)
        {
            string nodesFile = args.Length > 0 ? args[0] : "nodes.txt";
            int groupNo = args.Length > 1 ? int.Parse(args[1]) : 1;
            double deflection = args.Length > 2 ? double.Parse(args[2], CI) : 0.5;
            string outDir = args.Length > 3 ? args[3] : "out";
            double step = args.Length > 4 ? double.Parse(args[4], CI) : 2.0;
            Directory.CreateDirectory(outDir);

            List<Section> all = LoadSections(nodesFile);
            Section design = all.First(s => s.Kind == "Design");
            List<Section> group = all.Where(s => s.Kind != "Design" && s.GroupNo == groupNo).ToList();
            if (group.Count < 1) { Console.WriteLine("该段无线，无法成面"); return 1; }

            double s0 = group.Min(s => s.Sta.Min());
            double s1 = group.Max(s => s.Sta.Max());
            List<Section> sections = new List<Section> { design.Clip(s0, s1) };
            sections.AddRange(group);

            Console.WriteLine("段 {0}：桩号 {1:F2}–{2:F2}，{3} 条线", groupNo, s0, s1, sections.Count);
            foreach (Section s in sections) Console.WriteLine("  {0,-10} 节点 {1,4}  桩 {2:F2}–{3:F2}",
                s.Name, s.Pts.Count, s.Sta.First(), s.Sta.Last());

            string triFile = Path.Combine(outDir, "tris.csv");
            using (var tw = new StreamWriter(triFile, false))
            {
                tw.WriteLine("X0,Y0,Z0,X1,Y1,Z1,X2,Y2,Z2");
                List<BandStat> stats = new List<BandStat>();
                foreach (double[] span in StationSpans(sections))
                {
                    double lo = span[0], hi = span[1];
                    List<Section> act = sections.Where(s => s.Sta.First() <= lo + 0.01 && s.Sta.Last() >= hi - 0.01).ToList();
                    Console.WriteLine("桩号 {0:F2}–{1:F2}：在册 {2} 条（{3}）", lo, hi, act.Count,
                        string.Join("/", act.Select(x => x.Name)));
                    for (int i = 0; i < act.Count - 1; i++)
                    {
                        BandStat st = Band(act[i], act[i + 1], lo, hi, step, deflection, tw);
                        if (st != null) stats.Add(st);
                    }
                }

                int n = stats.Sum(s => s.Tris);
                Console.WriteLine();
                Console.WriteLine("合计：{0} 带，三角 {1}，曲面面积 {2:F1}，竖壁 {3:F2}%，退化三角 {4}",
                    stats.Count, n, stats.Sum(s => s.Area),
                    n == 0 ? 0 : stats.Sum(s => s.Wall * s.Tris) / n,
                    stats.Sum(s => s.Degenerate));
            }
            return 0;
        }

        private static List<double[]> StationSpans(List<Section> sections)
        {
            List<double> raw = new List<double>();
            foreach (Section s in sections) { raw.Add(s.Sta.First()); raw.Add(s.Sta.Last()); }
            raw.Sort();
            List<double> cuts = new List<double>();
            foreach (double x in raw) if (cuts.Count == 0 || x - cuts[cuts.Count - 1] > 0.05) cuts.Add(x);
            List<double[]> spans = new List<double[]>();
            for (int i = 0; i < cuts.Count - 1; i++) spans.Add(new[] { cuts[i], cuts[i + 1] });
            return spans;
        }

        private static BandStat Band(Section a, Section b, double lo, double hi, double step, double deflection, StreamWriter tw)
        {
            Section ca = a.Clip(lo, hi);
            Section cb = b.Clip(lo, hi);
            List<double> grid = Section.StationGrid(ca, cb, step);
            if (grid.Count < 2) return null;
            Section ra = ca.Resample(grid);
            Section rb = cb.Resample(grid);

            TopoDS_Shape shape = Loft(ra, rb);
            if (shape == null) { Console.WriteLine("    {0}→{1} 蒙皮失败", a.Name, b.Name); return null; }
            new BRepMesh_IncrementalMesh(shape, deflection, false, 0.35, true);

            List<gp_Pnt[]> tris = MeshTris(shape);
            foreach (gp_Pnt[] t in tris) tw.WriteLine(Grad(t));

            BandStat st = Measure(ra, rb, tris);
            Console.WriteLine("    {0,-18} 桩{1,7:F1}–{2,-7:F1} 三角{3,7} 面积{4,9:F1} 坡率1:{5,6:F3}({6:F3}~{7:F3}) 应1:{8:F3} 竖壁{9,5:F1}% 退化{10,3} 离线{11:F3}",
                st.Name, lo, hi, st.Tris, st.Area, st.Ratio, st.RatioLo, st.RatioHi, st.Expect,
                st.Wall, st.Degenerate, st.NodeDist);
            return st;
        }

        private static string Grad(gp_Pnt[] t)
        {
            return string.Format(CI, "{0:F4},{1:F4},{2:F4},{3:F4},{4:F4},{5:F4},{6:F4},{7:F4},{8:F4}",
                t[0].X(), t[0].Y(), t[0].Z(), t[1].X(), t[1].Y(), t[1].Z(), t[2].X(), t[2].Y(), t[2].Z());
        }

        private static List<Section> LoadSections(string file)
        {
            List<Section> list = new List<Section>();
            foreach (string raw in File.ReadAllLines(file).Skip(2))
            {
                string[] c = raw.Split(new[] { " | " }, StringSplitOptions.None);
                if (c.Length < 11) continue;
                string kind = c[0];
                int level = int.Parse(c[1]);
                int grp = int.Parse(c[3]);
                int lineNo = int.Parse(c[5]);
                Section s = list.FirstOrDefault(x => x.Kind == kind && x.GroupNo == grp && x.Level == level && x.LineNo == lineNo);
                if (s == null)
                {
                    s = new Section { Kind = kind, Level = level, LineNo = lineNo, GroupNo = grp };
                    list.Add(s);
                }
                s.Pts.Add(new gp_Pnt(double.Parse(c[8], CI), double.Parse(c[9], CI), double.Parse(c[10], CI)));
                s.Sta.Add(double.Parse(c[7], CI));
            }
            return list;
        }

        private static TopoDS_Shape Loft(Section a, Section b)
        {
            try
            {
                var thru = new BRepOffsetAPI_ThruSections(false, true);
                thru.AddWire(WireOf(a));
                thru.AddWire(WireOf(b));
                thru.Build();
                if (!thru.IsDone()) return null;
                return thru.Shape();
            }
            catch (Exception ex)
            {
                Console.WriteLine("    蒙皮异常（{0}→{1}）：{2}", a.Name, b.Name, ex.Message);
                return null;
            }
        }

        private static TopoDS_Wire WireOf(Section s)
        {
            var mk = new BRepBuilderAPI_MakePolygon();
            foreach (gp_Pnt p in s.Pts) mk.Add(p);
            mk.Build();
            return mk.Wire();
        }

        private static List<gp_Pnt[]> MeshTris(TopoDS_Shape shape)
        {
            List<gp_Pnt[]> tris = new List<gp_Pnt[]>();
            var ex = new TopExp_Explorer(shape, TopAbs_ShapeEnum.TopAbs_FACE);
            while (ex.More())
            {
                TopoDS_Face face = TopoDS.Face(ex.Current());
                TopLoc_Location loc = new TopLoc_Location();
                Poly_Triangulation poly = BRep_Tool.Triangulation(face, loc);
                if (poly != null)
                {
                    gp_Trsf trsf = loc.Transformation();
                    gp_Pnt[] nodes = poly.NodesToArray();
                    foreach (Poly_Triangle tl in poly.TrianglesToArray())
                    {
                        tris.Add(new[]
                        {
                            nodes[tl.Value(1) - 1].Transformed(trsf),
                            nodes[tl.Value(2) - 1].Transformed(trsf),
                            nodes[tl.Value(3) - 1].Transformed(trsf)
                        });
                    }
                }
                ex.Next();
            }
            return tris;
        }

        private static BandStat Measure(Section a, Section b, List<gp_Pnt[]> tris)
        {
            BandStat st = new BandStat { Name = a.Name + "→" + b.Name, Tris = tris.Count };
            List<double> ratios = new List<double>();
            foreach (gp_Pnt[] t in tris)
            {
                gp_Vec n = new gp_Vec(t[0], t[1]).Crossed(new gp_Vec(t[0], t[2]));
                double area = n.Magnitude() * 0.5;
                st.Area += area;
                if (area < 1e-4) st.Degenerate++;
                double flat = Math.Sqrt(n.X() * n.X() + n.Y() * n.Y());
                double rise = Math.Abs(n.Z());
                if (rise < flat * 0.05) { st.Wall++; continue; }
                ratios.Add(rise / flat);
            }
            st.Ratio = Quantile(ratios, 0.5);
            st.RatioLo = Quantile(ratios, 0.1);
            st.RatioHi = Quantile(ratios, 0.9);
            st.Expect = ExpectedRatio(a, b);
            st.NodeDist = MaxNodeDistance(tris.SelectMany(t => t).ToList(), a, b);
            st.Wall = st.Tris == 0 ? 0 : st.Wall / st.Tris * 100.0;
            return st;
        }

        private static double ExpectedRatio(Section a, Section b)
        {
            gp_Pnt p = a.Pts[0], q = b.Pts[0];
            double dh = Math.Sqrt((q.X() - p.X()) * (q.X() - p.X()) + (q.Y() - p.Y()) * (q.Y() - p.Y()));
            double dz = Math.Abs(q.Z() - p.Z());
            return dz < 1e-6 ? 0 : dh / dz;
        }

        private static double MaxNodeDistance(List<gp_Pnt> verts, Section a, Section b)
        {
            double worst = 0;
            foreach (Section s in new[] { a, b })
            {
                foreach (gp_Pnt p in s.Pts)
                {
                    double best = double.MaxValue;
                    foreach (gp_Pnt q in verts)
                    {
                        double d = p.Distance(q);
                        if (d < best) best = d;
                    }
                    if (best > worst) worst = best;
                }
            }
            return worst;
        }

        private static double Quantile(List<double> v, double q)
        {
            if (v.Count == 0) return 0;
            List<double> sorted = v.OrderBy(x => x).ToList();
            return sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * q))];
        }
    }
}
