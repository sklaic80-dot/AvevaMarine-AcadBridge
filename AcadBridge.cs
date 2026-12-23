using System;
using System.Collections;
using System.Globalization;
using System.Runtime.InteropServices;
using Aveva.PDMS.PMLNet;

[assembly: PMLNetCallable()]

    /// <summary>
    /// AutoCAD side of the round trip (late-bound COM, no interop DLLs). It never touches AVEVA:
    /// PML exports the DXF and draws the result with marAPI MARDRAFTING.
    /// .NET 4.0 / C# 4, x86.
    /// </summary>
    internal static class AcadWorker
    {
        const string EditLayer = "AVEVA_EDIT";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Step 1: open the DXF, scale up, LTSCALE up, lock layers, AVEVA_EDIT current.</summary>
        public static string OpenInAutoCad(string dxfPath, string scaleText)
        {
            try
            {
                double scale = ParseScale(scaleText);
                if (!System.IO.File.Exists(dxfPath)) return "ERROR: DXF not found: " + dxfPath;

                dynamic acad = GetAcad(true);
                acad.Visible = true;
                dynamic doc = acad.Documents.Open(dxfPath, false);
                doc.Activate();

                dynamic layers = doc.Layers;
                int lc = layers.Count;
                bool[] wasLocked = new bool[lc], wasFrozen = new bool[lc], wasOff = new bool[lc];
                for (int i = 0; i < lc; i++)
                {
                    dynamic l = layers.Item(i);
                    try
                    {
                        wasLocked[i] = (bool)l.Lock; wasFrozen[i] = (bool)l.Freeze; wasOff[i] = !(bool)l.LayerOn;
                        l.Lock = false; l.LayerOn = true; l.Freeze = false;
                    }
                    catch (Exception) { }
                }

                // native SCALE is much faster than per-entity COM calls; fall back if it fails
                bool scaled = false;
                try
                {
                    try { doc.ActiveSpace = 1; } catch (Exception) { }
                    int before = (int)doc.ModelSpace.Count;
                    doc.SendCommand("\u0003\u0003_.SCALE _ALL  0,0,0 " + scale.ToString(Inv) + " ");
                    WaitForIdle(doc);
                    scaled = before > 0;
                }
                catch (Exception) { scaled = false; }
                if (!scaled)
                {
                    double[] bp = new double[] { 0, 0, 0 };
                    foreach (dynamic ent in doc.ModelSpace)
                    {
                        try { ent.ScaleEntity(bp, scale); } catch (Exception) { }
                    }
                }
                doc.SetVariable("LTSCALE", (double)doc.GetVariable("LTSCALE") * scale);

                for (int i = 0; i < lc; i++)
                {
                    dynamic l = layers.Item(i);
                    try
                    {
                        if (wasFrozen[i]) l.Freeze = true;
                        if (wasOff[i]) l.LayerOn = false;
                        if (wasLocked[i]) l.Lock = true;
                    }
                    catch (Exception) { }
                }

                dynamic edit = layers.Add(EditLayer);
                edit.color = 1; // red
                doc.ActiveLayer = edit;

                try { acad.ZoomExtents(); } catch (Exception) { }
                return "OK";
            }
            catch (Exception ex) { return "ERROR: " + ex.Message; }
        }

        /// <summary>
        /// Step 2: restore LTSCALE and return AVEVA_EDIT entities already divided by the scale.
        /// Rows (all values strings, invariant culture, degrees for angles):
        /// LINE x1 y1 x2 y2 | CIRCLE cx cy r | ARC x1 y1 x2 y2 sweepDeg (counter-clockwise) | TEXT x y height rot text
        /// The first row is "ERROR", message on failure.
        /// </summary>
        public static ArrayList GetEditEntities(string scaleText)
        {
            ArrayList rows = new ArrayList();
            try
            {
                // trailing "m" = keep model-size coordinates (the AVEVA view carries the 1:N scale)
                bool model = scaleText != null && scaleText.Trim().EndsWith("m", StringComparison.OrdinalIgnoreCase);
                if (model) scaleText = scaleText.Trim().TrimEnd('m', 'M');
                double s = ParseScale(scaleText);
                dynamic acad = GetAcad(false);
                if (acad == null) { rows.Add(Row("ERROR", "no running AutoCAD instance")); return rows; }
                dynamic doc = acad.ActiveDocument;
                doc.SetVariable("LTSCALE", (double)doc.GetVariable("LTSCALE") / s);
                if (model) s = 1.0;

                // select only AVEVA_EDIT entities inside AutoCAD instead of testing every entity over COM
                dynamic src = null;
                bool filtered = false;
                try
                {
                    dynamic sets = doc.SelectionSets;
                    try { sets.Item("AVEVA_RET").Delete(); } catch (Exception) { }
                    dynamic ss = sets.Add("AVEVA_RET");
                    ss.Select(5, Type.Missing, Type.Missing, new short[] { 8 }, new object[] { EditLayer });
                    src = ss;
                    filtered = true;
                }
                catch (Exception) { src = null; }
                if (src == null) src = doc.ModelSpace;
                bool needDxf = false;
                int n = src.Count;
                for (int i = 0; i < n; i++)
                {
                    dynamic ent = src.Item(i);
                    if (!filtered)
                    {
                        string layer = ent.Layer;
                        if (!string.Equals(layer, EditLayer, StringComparison.OrdinalIgnoreCase)) continue;
                    }
                    string kind = ent.ObjectName;
                    switch (kind)
                    {
                        case "AcDbLine":
                        {
                            double[] a = (double[])ent.StartPoint, b = (double[])ent.EndPoint;
                            rows.Add(Row("LINE", a[0] / s, a[1] / s, b[0] / s, b[1] / s));
                            break;
                        }
                        case "AcDbPolyline":
                        {
                            double[] c = (double[])ent.Coordinates; // x,y pairs; bulges ignored
                            int pts = c.Length / 2;
                            int segs = ((bool)ent.Closed) ? pts : pts - 1;
                            for (int k = 0; k < segs; k++)
                            {
                                int t = (k + 1) % pts;
                                rows.Add(Row("LINE", c[2 * k] / s, c[2 * k + 1] / s, c[2 * t] / s, c[2 * t + 1] / s));
                            }
                            break;
                        }
                        case "AcDbCircle":
                        {
                            double[] c = (double[])ent.Center;
                            rows.Add(Row("CIRCLE", c[0] / s, c[1] / s, (double)ent.Radius / s));
                            break;
                        }
                        case "AcDbArc":
                        {
                            double[] c = (double[])ent.Center;
                            double a1 = (double)ent.StartAngle, a2 = (double)ent.EndAngle, r = (double)ent.Radius / s;
                            double cx = c[0] / s, cy = c[1] / s;
                            double sweep = a2 - a1;
                            while (sweep <= 0) sweep += 2 * Math.PI;
                            rows.Add(Row("ARC", cx + r * Math.Cos(a1), cy + r * Math.Sin(a1),
                                cx + r * Math.Cos(a2), cy + r * Math.Sin(a2), sweep * 180.0 / Math.PI));
                            break;
                        }
                        case "AcDbRotatedDimension":
                        case "AcDbAlignedDimension":
                        {
                            // a dimension that cannot be read is skipped, never aborts the whole read
                            try
                            {
                                double[] p1 = GetPt(ent, "ExtLine1Point", "XLine1Point", "ExtLine1StartPoint"), p2 = GetPt(ent, "ExtLine2Point", "XLine2Point", "ExtLine2StartPoint"), dl = GetPt(ent, "TextPosition");
                                double dx, dy;
                                if (kind == "AcDbRotatedDimension")
                                {
                                    double rot = (double)ent.Rotation;
                                    dx = Math.Cos(rot); dy = Math.Sin(rot);
                                }
                                else
                                {
                                    double ex = p2[0] - p1[0], ey = p2[1] - p1[1], len = Math.Sqrt(ex * ex + ey * ey);
                                    if (len < 1e-12) break;
                                    dx = ex / len; dy = ey / len;
                                }
                                // DIMLIN x1 y1 x2 y2 dimLineX dimLineY dirX dirY
                                rows.Add(Row("DIMLIN", p1[0] / s, p1[1] / s, p2[0] / s, p2[1] / s, dl[0] / s, dl[1] / s, dx, dy));
                            }
                            catch (Exception ex) { needDxf = true; }
                            break;
                        }
                        case "AcDbRadialDimension":
                        {
                            try
                            {
                                double[] c = (double[])ent.Center, ch = (double[])ent.ChordPoint;
                                double r = Math.Sqrt((ch[0] - c[0]) * (ch[0] - c[0]) + (ch[1] - c[1]) * (ch[1] - c[1]));
                                // DIMRAD cx cy r chordX chordY
                                rows.Add(Row("DIMRAD", c[0] / s, c[1] / s, r / s, ch[0] / s, ch[1] / s));
                            }
                            catch (Exception ex) { needDxf = true; }
                            break;
                        }
                        case "AcDbDiametricDimension":
                        {
                            try
                            {
                                double[] a = (double[])ent.ChordPoint, b = (double[])ent.FarChordPoint;
                                double cx = (a[0] + b[0]) / 2, cy = (a[1] + b[1]) / 2;
                                double r = Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1])) / 2;
                                // DIMDIA cx cy r chordX chordY
                                rows.Add(Row("DIMDIA", cx / s, cy / s, r / s, a[0] / s, a[1] / s));
                            }
                            catch (Exception ex) { needDxf = true; }
                            break;
                        }
                        case "AcDbText":
                        case "AcDbMText":
                        {
                            double[] p = (double[])ent.InsertionPoint;
                            ArrayList r = Row("TEXT", p[0] / s, p[1] / s, (double)ent.Height / s,
                                (double)ent.Rotation * 180.0 / Math.PI);
                            r.Add(CleanText((string)ent.TextString));
                            rows.Add(r);
                            break;
                        }
                        case "AcDbSpline":
                        {
                            try
                            {
                                double[][] pts = SplinePoints(ent);
                                for (int k = 0; k + 1 < pts.Length; k++)
                                    rows.Add(Row("LINE", pts[k][0] / s, pts[k][1] / s, pts[k + 1][0] / s, pts[k + 1][1] / s));
                            }
                            catch (Exception ex) { rows.Add(Row("SKIP", "spline " + ex.Message)); }
                            break;
                        }
                        default:
                            rows.Add(Row("SKIP", "unsupported " + kind));
                            break;
                    }
                }
                if (needDxf) ReadDimsViaDxf(acad, doc, s, rows);
            }
            catch (Exception ex) { rows.Clear(); rows.Add(Row("ERROR", ex.Message)); }
            return rows;
        }

        // Copies the AVEVA_EDIT entities into a scratch document, scales them down by "divide"
        // around 0,0,0 and saves that document as DXF. The user's document is never touched.
        static string CopyEditToDxf(dynamic acad, dynamic doc, double divide, string path)
        {
            System.Collections.Generic.List<object> ents = new System.Collections.Generic.List<object>();
            bool got = false;
            try
            {
                dynamic ss = doc.SelectionSets.Item("AVEVA_RET");
                int n = ss.Count;
                for (int i = 0; i < n; i++) ents.Add(ss.Item(i));
                got = true;
            }
            catch (Exception) { ents.Clear(); }
            if (!got)
            {
                foreach (dynamic e in doc.ModelSpace)
                    if (string.Equals((string)e.Layer, EditLayer, StringComparison.OrdinalIgnoreCase)) ents.Add(e);
            }
            if (ents.Count == 0) throw new InvalidOperationException("no entities on " + EditLayer);

            string wbErr = "";
            try
            {
                // WBLOCK takes the selection set itself (no entity array), then reopen that DWG, scale, save as DXF
                string dwg = System.IO.Path.ChangeExtension(path, ".dwg");
                if (System.IO.File.Exists(dwg)) System.IO.File.Delete(dwg);
                dynamic wss = doc.SelectionSets.Item("AVEVA_RET");
                doc.Wblock(dwg, wss);
                if (!System.IO.File.Exists(dwg)) throw new InvalidOperationException("WBLOCK wrote nothing");
                dynamic wd = acad.Documents.Open(dwg, false);
                try
                {
                    if (Math.Abs(divide - 1.0) > 1e-9)
                    {
                        double[] bp0 = new double[] { 0, 0, 0 };
                        foreach (dynamic e2 in wd.ModelSpace)
                        {
                            try { e2.ScaleEntity(bp0, 1.0 / divide); } catch (Exception) { }
                            // dimension text/arrows follow the dimension scale, so shrink it too and keep the model value shown
                            try
                            {
                                if (((string)e2.ObjectName).EndsWith("Dimension", StringComparison.Ordinal))
                                {
                                    e2.ScaleFactor = (double)e2.ScaleFactor / divide;
                                    e2.LinearScaleFactor = (double)e2.LinearScaleFactor * divide;
                                }
                            }
                            catch (Exception) { }
                        }
                    }
                    if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                    wd.SaveAs(path, 13);
                }
                finally { try { wd.Close(false); } catch (Exception) { } try { doc.Activate(); } catch (Exception) { } }
                if (System.IO.File.Exists(path)) return path;
            }
            catch (Exception ex) { wbErr = "WBLOCK: " + ex.Message + "; "; }

            dynamic nd = acad.Documents.Add();
            try
            {
                System.Collections.Generic.List<object> copies = new System.Collections.Generic.List<object>();
                dynamic dest = nd.ModelSpace;
                try
                {
                    object[] wrapped = new object[ents.Count];
                    for (int i = 0; i < wrapped.Length; i++) wrapped[i] = new DispatchWrapper(ents[i]);
                    foreach (object c in (Array)doc.CopyObjects(wrapped, dest)) copies.Add(c);
                }
                catch (Exception)
                {
                    // bulk copy rejected: copy entity by entity
                    copies.Clear();
                    foreach (object e1 in ents)
                    {
                        try
                        {
                            object[] one = new object[] { new DispatchWrapper(e1) };
                            foreach (object c in (Array)doc.CopyObjects(one, dest)) copies.Add(c);
                        }
                        catch (Exception) { }
                    }
                }
                if (copies.Count == 0) throw new InvalidOperationException(wbErr + "CopyObjects copied nothing");
                if (Math.Abs(divide - 1.0) > 1e-9)
                {
                    double[] bp = new double[] { 0, 0, 0 };
                    foreach (dynamic c in copies) { try { c.ScaleEntity(bp, 1.0 / divide); } catch (Exception) { } }
                }
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                nd.SaveAs(path, 13); // acR2000 DXF
            }
            finally { try { nd.Close(false); } catch (Exception) { } try { doc.Activate(); } catch (Exception) { } }
            if (!System.IO.File.Exists(path)) throw new InvalidOperationException("DXF was not written");
            return path;
        }

        // Step 2 alternative: DXF of the AVEVA_EDIT entities scaled by 1/scale, for DwgDxfImport.
        public static string ExportEditDxf(string scaleText)
        {
            try
            {
                double s = ParseScale(scaleText.Trim().TrimEnd('m', 'M'));
                dynamic acad = GetAcad(false);
                if (acad == null) return "ERROR: no running AutoCAD instance";
                dynamic doc = acad.ActiveDocument;
                doc.SetVariable("LTSCALE", (double)doc.GetVariable("LTSCALE") / s);
                try
                {
                    dynamic sets = doc.SelectionSets;
                    try { sets.Item("AVEVA_RET").Delete(); } catch (Exception) { }
                    dynamic ss = sets.Add("AVEVA_RET");
                    ss.Select(5, Type.Missing, Type.Missing, new short[] { 8 }, new object[] { EditLayer });
                }
                catch (Exception) { }
                return CopyEditToDxf(acad, doc, s, System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aveva_return.dxf"));
            }
            catch (Exception ex) { return "ERROR: " + ex.Message; }
        }

        // The COM dimension objects do not expose definition points, so read them from a scratch DXF.
        static void ReadDimsViaDxf(dynamic acad, dynamic doc, double s, ArrayList rows)
        {
            try
            {
                string tmp;
                try { tmp = CopyEditToDxf(acad, doc, 1.0, System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aveva_dims.dxf")); }
                catch (Exception ex2) { rows.Add(Row("SKIP", "dim dxf: " + ex2.Message)); return; }

                string[] ln = System.IO.File.ReadAllLines(tmp);
                bool inEnt = false, isDim = false;
                System.Collections.Generic.Dictionary<int, double> v = new System.Collections.Generic.Dictionary<int, double>();
                string layer = "";
                for (int i = 0; i + 1 < ln.Length; i += 2)
                {
                    int code; if (!int.TryParse(ln[i].Trim(), out code)) continue;
                    string val = ln[i + 1].Trim();
                    if (code == 0)
                    {
                        if (isDim && string.Equals(layer, EditLayer, StringComparison.OrdinalIgnoreCase)) AddDimRow(v, s, rows);
                        inEnt = true; isDim = (val == "DIMENSION"); layer = ""; v.Clear();
                        continue;
                    }
                    if (!inEnt || !isDim) continue;
                    if (code == 8) layer = val;
                    else
                    {
                        double d;
                        if (double.TryParse(val, NumberStyles.Float, Inv, out d) && !v.ContainsKey(code)) v[code] = d;
                    }
                }
                if (isDim && string.Equals(layer, EditLayer, StringComparison.OrdinalIgnoreCase)) AddDimRow(v, s, rows);
            }
            catch (Exception ex) { rows.Add(Row("SKIP", "dim dxf " + ex.Message)); }
        }

        static void AddDimRow(System.Collections.Generic.Dictionary<int, double> v, double s, ArrayList rows)
        {
            Func<int, double> g = delegate(int k) { double d; return v.TryGetValue(k, out d) ? d : 0; };
            int type = (int)g(70) & 7;
            if (type == 0 || type == 1)
            {
                double x1 = g(13), y1 = g(23), x2 = g(14), y2 = g(24), dx, dy;
                if (type == 0) { double r = g(50) * Math.PI / 180.0; dx = Math.Cos(r); dy = Math.Sin(r); }
                else
                {
                    double ex = x2 - x1, ey = y2 - y1, len = Math.Sqrt(ex * ex + ey * ey);
                    if (len < 1e-12) return;
                    dx = ex / len; dy = ey / len;
                }
                rows.Add(Row("DIMLIN", x1 / s, y1 / s, x2 / s, y2 / s, g(10) / s, g(20) / s, dx, dy));
            }
            else if (type == 3)
            {
                double ax = g(10), ay = g(20), bx = g(15), by = g(25);
                double r = Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by)) / 2;
                rows.Add(Row("DIMDIA", (ax + bx) / 2 / s, (ay + by) / 2 / s, r / s, ax / s, ay / s));
            }
            else if (type == 4)
            {
                double cx = g(10), cy = g(20), px = g(15), py = g(25);
                double r = Math.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
                rows.Add(Row("DIMRAD", cx / s, cy / s, r / s, px / s, py / s));
            }
            else rows.Add(Row("SKIP", "unsupported dimension type " + type));
        }

        // Spline -> polyline points: De Boor evaluation of the B-spline (control points, knots, degree).
        static double[][] SplinePoints(dynamic ent)
        {
            double[] cp = (double[])ent.ControlPoints;
            double[] kn = (double[])ent.Knots;
            int deg = (int)ent.Degree, n = cp.Length / 3;
            if (n < 2 || kn.Length != n + deg + 1)
            {
                double[] fp = (double[])ent.FitPoints; // fall back to the fit points
                double[][] f = new double[fp.Length / 3][];
                for (int i = 0; i < f.Length; i++) f[i] = new double[] { fp[3 * i], fp[3 * i + 1] };
                if (f.Length < 2) throw new InvalidOperationException("no points");
                return f;
            }
            int samples = Math.Max(24, n * 10);
            double t0 = kn[deg], t1 = kn[n];
            double[][] res = new double[samples + 1][];
            for (int i = 0; i <= samples; i++)
            {
                double t = t0 + (t1 - t0) * i / samples;
                if (i == samples) t = t1 - 1e-12 * Math.Max(1.0, Math.Abs(t1));
                int k = deg;
                while (k < n - 1 && t >= kn[k + 1]) k++;
                double[] dx = new double[deg + 1], dy = new double[deg + 1];
                for (int j = 0; j <= deg; j++) { dx[j] = cp[3 * (j + k - deg)]; dy[j] = cp[3 * (j + k - deg) + 1]; }
                for (int r = 1; r <= deg; r++)
                    for (int j = deg; j >= r; j--)
                    {
                        double den = kn[j + 1 + k - r] - kn[j + k - deg];
                        double a = den == 0 ? 0 : (t - kn[j + k - deg]) / den;
                        dx[j] = (1 - a) * dx[j - 1] + a * dx[j];
                        dy[j] = (1 - a) * dy[j - 1] + a * dy[j];
                    }
                res[i] = new double[] { dx[deg], dy[deg] };
            }
            return res;
        }

        static string CleanText(string t)
        {
            t = t.Replace("\r", " ").Replace("\n", " ").Replace("\\P", " ");
            t = System.Text.RegularExpressions.Regex.Replace(t, @"\\[LlOoKk]", "");
            t = System.Text.RegularExpressions.Regex.Replace(t, @"\\[A-Za-z][^;]*;", "");
            return t.Replace("{", "").Replace("}", "").Replace("|", "/").Trim();
        }

        static double[] GetPt(object o, params string[] names)
        {
            foreach (string n in names)
            {
                try { return (double[])o.GetType().InvokeMember(n, System.Reflection.BindingFlags.GetProperty, null, o, null); }
                catch (Exception) { }
            }
            throw new InvalidOperationException("no property " + string.Join("/", names) + "; members: " + Members(o));
        }

        static string Members(object o)
        {
            try
            {
                System.Runtime.InteropServices.ComTypes.ITypeInfo ti = ((IDispatchEx)o).GetTypeInfo(0, 0);
                IntPtr pa; ti.GetTypeAttr(out pa);
                System.Runtime.InteropServices.ComTypes.TYPEATTR ta = (System.Runtime.InteropServices.ComTypes.TYPEATTR)Marshal.PtrToStructure(pa, typeof(System.Runtime.InteropServices.ComTypes.TYPEATTR));
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                for (int i = 0; i < ta.cFuncs; i++)
                {
                    IntPtr pf; ti.GetFuncDesc(i, out pf);
                    System.Runtime.InteropServices.ComTypes.FUNCDESC fd = (System.Runtime.InteropServices.ComTypes.FUNCDESC)Marshal.PtrToStructure(pf, typeof(System.Runtime.InteropServices.ComTypes.FUNCDESC));
                    string[] nm = new string[1]; int c;
                    ti.GetNames(fd.memid, nm, 1, out c);
                    string t = nm[0];
                    if (t.IndexOf("Point", StringComparison.OrdinalIgnoreCase) >= 0 || t.IndexOf("Line", StringComparison.OrdinalIgnoreCase) >= 0)
                        if (sb.ToString().IndexOf(" " + t + ",") < 0) sb.Append(" " + t + ",");
                    ti.ReleaseFuncDesc(pf);
                }
                ti.ReleaseTypeAttr(pa);
                return sb.ToString();
            }
            catch (Exception e) { return "(" + e.Message + ")"; }
        }

        [ComImport, Guid("00020400-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDispatchEx
        {
            int GetTypeInfoCount();
            [return: MarshalAs(UnmanagedType.Interface)]
            System.Runtime.InteropServices.ComTypes.ITypeInfo GetTypeInfo(int iTInfo, int lcid);
        }

        static void WaitForIdle(dynamic doc)
        {
            for (int i = 0; i < 1200; i++)
            {
                try { if ((short)doc.GetVariable("CMDACTIVE") == 0) return; }
                catch (COMException) { }
                System.Threading.Thread.Sleep(100);
            }
        }

        static ArrayList Row(string type, params object[] values)
        {
            ArrayList r = new ArrayList();
            r.Add(type);
            foreach (object v in values)
                r.Add(v is double ? ((double)v).ToString("0.######", Inv) : v.ToString());
            return r;
        }

        static double ParseScale(string s)
        {
            if (s == null) return 50.0;
            s = s.Trim();
            int c = s.IndexOf(':');
            if (c >= 0) s = s.Substring(c + 1);
            double v;
            if (!double.TryParse(s, NumberStyles.Float, Inv, out v) || v <= 0.0)
                throw new ArgumentException("Invalid scale: " + s);
            return v;
        }

        static dynamic GetAcad(bool create)
        {
            try { return Marshal.GetActiveObject("AutoCAD.Application"); }
            catch (COMException)
            {
                if (!create) return null;
                Type t = Type.GetTypeFromProgID("AutoCAD.Application");
                if (t == null) throw new InvalidOperationException("AutoCAD is not installed/registered");
                return Activator.CreateInstance(t);
            }
        }
    }

    [PMLNetCallable]
    public class AcadBridge
    {
        [PMLNetCallable]
        public AcadBridge() { }

        [PMLNetCallable]
        public void Assign(AcadBridge that) { }

        [PMLNetCallable]
        public string OpenInAutoCad(string dxfPath, string scaleText)
        {
            using (new ComRetry()) { return AcadWorker.OpenInAutoCad(dxfPath, scaleText); }
        }

        static System.Collections.Generic.List<string> rowCache = new System.Collections.Generic.List<string>();

        // Reads the AVEVA_EDIT entities into a cache. Returns the row count, or "ERROR: ..." on failure.
        [PMLNetCallable]
        public string PrepareEntities(string scaleText)
        {
            rowCache.Clear();
            ArrayList all;
            using (new ComRetry()) { all = AcadWorker.GetEditEntities(scaleText); }
            foreach (ArrayList row in all)
            {
                string[] f = new string[row.Count];
                for (int i = 0; i < row.Count; i++) f[i] = row[i].ToString().Replace("|", "/");
                rowCache.Add(string.Join("|", f));
            }
            if (rowCache.Count > 0 && rowCache[0].StartsWith("ERROR|"))
            {
                string msg = "ERROR: " + rowCache[0].Substring(6);
                rowCache.Clear();
                return msg;
            }
            return rowCache.Count.ToString();
        }

        // Writes the AVEVA_EDIT entities (scaled by 1/scale) to a temp DXF; returns its path or "ERROR: ...".
        [PMLNetCallable]
        public string ExportEditDxf(string scaleText)
        {
            using (new ComRetry()) { return AcadWorker.ExportEditDxf(scaleText); }
        }

        // Row i (1-based) as "TYPE|v1|v2|...".
        [PMLNetCallable]
        public string GetEditRow(string index)
        {
            int i;
            if (!int.TryParse(index, out i) || i < 1 || i > rowCache.Count) return "";
            return rowCache[i - 1];
        }
    }

[ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IOleMessageFilter
{
    [PreserveSig] int HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo);
    [PreserveSig] int RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType);
    [PreserveSig] int MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType);
}

// Makes COM retry calls that AutoCAD rejects while it is busy (RPC_E_CALL_REJECTED).
internal sealed class ComRetry : IOleMessageFilter, IDisposable
{
    [DllImport("Ole32.dll")]
    static extern int CoRegisterMessageFilter(IOleMessageFilter newFilter, out IOleMessageFilter oldFilter);

    IOleMessageFilter old;
    bool registered;

    public ComRetry()
    {
        try { registered = CoRegisterMessageFilter(this, out old) == 0; }
        catch (Exception) { registered = false; }
    }

    public void Dispose()
    {
        if (!registered) return;
        IOleMessageFilter ignored;
        try { CoRegisterMessageFilter(old, out ignored); } catch (Exception) { }
        registered = false;
    }

    public int HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo) { return 0; }

    public int RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType)
    {
        // SERVERCALL_RETRYLATER = 2: retry after 200 ms, give up after 3 min
        if (dwRejectType == 2 && dwTickCount < 180000) return 200;
        return -1;
    }

    public int MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType) { return 2; }
}
