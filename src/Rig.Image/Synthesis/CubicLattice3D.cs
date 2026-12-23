using System.Globalization;
using System.Text;
using Rig.Image.Pathways;

namespace Rig.Image.Synthesis;

/// <summary>A 3D point or vector in double precision.</summary>
/// <param name="X">U / X axis coordinate.</param>
/// <param name="Y">V / Y axis coordinate.</param>
/// <param name="Z">W / Z axis coordinate.</param>
public readonly record struct Vec3(double X, double Y, double Z)
{
    /// <summary>Vector addition.</summary>
    public static Vec3 Add(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    /// <summary>Vector subtraction.</summary>
    public static Vec3 Subtract(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    /// <summary>Scalar multiplication.</summary>
    public static Vec3 Multiply(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    /// <summary>Vector addition.</summary>
    public static Vec3 operator +(Vec3 a, Vec3 b) => Add(a, b);

    /// <summary>Vector subtraction.</summary>
    public static Vec3 operator -(Vec3 a, Vec3 b) => Subtract(a, b);

    /// <summary>Scalar multiplication.</summary>
    public static Vec3 operator *(Vec3 a, double s) => Multiply(a, s);

    /// <summary>Dot product.</summary>
    public static double Dot(Vec3 a, Vec3 b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

    /// <summary>Cross product.</summary>
    public static Vec3 Cross(Vec3 a, Vec3 b) => new(
        (a.Y * b.Z) - (a.Z * b.Y),
        (a.Z * b.X) - (a.X * b.Z),
        (a.X * b.Y) - (a.Y * b.X));

    /// <summary>Unit vector along this direction.</summary>
    public Vec3 Normalized()
    {
        var len = Math.Sqrt((X * X) + (Y * Y) + (Z * Z));
        return len < 1e-12 ? new Vec3(0, 0, 0) : new Vec3(X / len, Y / len, Z / len);
    }

    /// <summary>Cyclic 3-fold permutation <c>T(u, v, w) = (v, w, u)</c>.</summary>
    public Vec3 CyclicPermute() => new(Y, Z, X);
}

/// <summary>Integer coordinate of one unit voxel in a 3D cubic lattice.</summary>
/// <param name="U">Integer U coordinate.</param>
/// <param name="V">Integer V coordinate.</param>
/// <param name="W">Integer W coordinate.</param>
public readonly record struct VoxelCoord(int U, int V, int W)
{
    /// <summary>Cyclic 3-fold permutation <c>T(u, v, w) = (v, w, u)</c>.</summary>
    public VoxelCoord CyclicPermute() => new(V, W, U);
}

/// <summary>True 3D pinhole perspective camera (with orthographic fallback when <c>fovDegrees &lt;= 0.1</c>).</summary>
public sealed class PerspectiveCamera
{
    private readonly Vec3 _fwd;
    private readonly Vec3 _right;
    private readonly Vec3 _up;
    private readonly double _focal;
    private readonly bool _orthographic;

    /// <summary>Constructs a camera placed at <paramref name="eye"/> looking at <paramref name="target"/>.</summary>
    public PerspectiveCamera(Vec3 eye, Vec3 target, Vec3 upHint, double fovDegrees = 18.0)
    {
        Eye = eye;
        _fwd = (target - eye).Normalized();
        _right = Vec3.Cross(_fwd, upHint).Normalized();
        _up = Vec3.Cross(_right, _fwd).Normalized();
        _orthographic = fovDegrees <= 0.1;
        _focal = _orthographic ? 1.0 : 1.0 / Math.Tan(fovDegrees * Math.PI / 360.0);
    }

    /// <summary>Camera position in world coordinates.</summary>
    public Vec3 Eye { get; }

    /// <summary>Projects a 3D world point to normalized camera screen <c>(X, Y)</c> and forward depth <c>Depth</c>.</summary>
    public (double X, double Y, double Depth) Project(Vec3 point)
    {
        var d = point - Eye;
        var z = Vec3.Dot(d, _fwd);
        var x = Vec3.Dot(d, _right);
        var y = Vec3.Dot(d, _up);
        return _orthographic
            ? (x, -y, z)
            : ((x * _focal) / z, (-y * _focal) / z, z);
    }
}

/// <summary>Directional 3-plane colour palette for an orthogonal cubic lattice mark.</summary>
/// <param name="TopStops">Gradient stops for the <c>+w</c> top plane.</param>
/// <param name="LeftStops">Gradient stops for the <c>+v</c> left plane.</param>
/// <param name="RightStops">Gradient stops for the <c>+u</c> right plane.</param>
/// <param name="FaviconTop">High-contrast flat top colour for 32x32 favicons.</param>
/// <param name="FaviconLeft">High-contrast flat left colour for 32x32 favicons.</param>
/// <param name="FaviconRight">High-contrast flat right colour for 32x32 favicons.</param>
/// <param name="ShadowColor">Contact shadow colour blended at over/under crossings.</param>
public sealed record CubicPalette(
    IReadOnlyList<SvgGradientStop> TopStops,
    IReadOnlyList<SvgGradientStop> LeftStops,
    IReadOnlyList<SvgGradientStop> RightStops,
    string FaviconTop,
    string FaviconLeft,
    string FaviconRight,
    string ShadowColor)
{
    /// <summary>Forged Burnt Orange-Red Ember palette (canonical <c>rtkelly-labs</c>).</summary>
    public static CubicPalette BurntEmber { get; } = new(
        TopStops: [new(0, "#ff9947"), new(50, "#f55b22"), new(100, "#db3b18")],
        LeftStops: [new(0, "#df3e1a"), new(55, "#be2418"), new(100, "#961618")],
        RightStops: [new(0, "#9c191a"), new(55, "#761016"), new(100, "#520a12")],
        FaviconTop: "#ff9442",
        FaviconLeft: "#e33b18",
        FaviconRight: "#731016",
        ShadowColor: "#280408");
}

/// <summary>An analytical directional crossing shadow attached to a specific face in cubic-lattice coordinates.</summary>
/// <param name="AttachVoxel">Receiving voxel after which the shadow polygon renders in painter's order.</param>
/// <param name="NormalKey">Face normal key (<c>+w</c>, <c>+v</c>, or <c>+u</c>).</param>
/// <param name="Polygon3D">Shadow polygon vertices in uncentred lattice coordinates.</param>
/// <param name="DarkPoint3D">3D start point of the shadow gradient (darkest edge).</param>
/// <param name="ClearPoint3D">3D end point of the shadow gradient (fades to transparent).</param>
/// <param name="MaxOpacity">Peak shadow opacity at <paramref name="DarkPoint3D"/>.</param>
public sealed record CrossingShadowSpec(
    VoxelCoord AttachVoxel,
    string NormalKey,
    IReadOnlyList<Vec3> Polygon3D,
    Vec3 DarkPoint3D,
    Vec3 ClearPoint3D,
    double MaxOpacity);

/// <summary>
/// Collision-checked 3D cubic lattice model with manifold <c>.obj</c> export and exact painter's-order perspective
/// SVG projection. Guarantees every rendered mark is physically buildable and 3D-printable.
/// </summary>
public sealed class CubicLattice3D
{
    private static readonly (string Key, int Dx, int Dy, int Dz, Vec3 Normal, Vec3[] Corners)[] FaceDefs =
    [
        ("+w", 0, 0, 1, new Vec3(0, 0, 1), [new(0, 0, 1), new(1, 0, 1), new(1, 1, 1), new(0, 1, 1)]),
        ("-w", 0, 0, -1, new Vec3(0, 0, -1), [new(0, 0, 0), new(0, 1, 0), new(1, 1, 0), new(1, 0, 0)]),
        ("+v", 0, 1, 0, new Vec3(0, 1, 0), [new(0, 1, 1), new(1, 1, 1), new(1, 1, 0), new(0, 1, 0)]),
        ("-v", 0, -1, 0, new Vec3(0, -1, 0), [new(0, 0, 1), new(0, 0, 0), new(1, 0, 0), new(1, 0, 1)]),
        ("+u", 1, 0, 0, new Vec3(1, 0, 0), [new(1, 0, 1), new(1, 0, 0), new(1, 1, 0), new(1, 1, 1)]),
        ("-u", -1, 0, 0, new Vec3(-1, 0, 0), [new(0, 0, 1), new(0, 1, 1), new(0, 1, 0), new(0, 0, 0)]),
    ];

    private readonly HashSet<VoxelCoord> _voxels;
    private readonly Vec3 _centroid;

    private CubicLattice3D(HashSet<VoxelCoord> voxels)
    {
        _voxels = voxels;
        double sumU = 0;
        double sumV = 0;
        double sumW = 0;
        foreach (var v in voxels)
        {
            sumU += v.U + 0.5;
            sumV += v.V + 0.5;
            sumW += v.W + 0.5;
        }

        _centroid = new Vec3(sumU / voxels.Count, sumV / voxels.Count, sumW / voxels.Count);
    }

    /// <summary>Total number of unit voxels in this lattice.</summary>
    public int VoxelCount => _voxels.Count;

    /// <summary>Returns <see langword="true"/> when <paramref name="coord"/> is occupied.</summary>
    public bool Contains(VoxelCoord coord) => _voxels.Contains(coord);

    /// <summary>
    /// Constructs a collision-free closed orthogonal loop from <paramref name="vertices"/>.
    /// Throws <see cref="InvalidOperationException"/> if any segment is non-orthogonal or intersects an existing voxel.
    /// </summary>
    public static CubicLattice3D FromClosedLoop(IReadOnlyList<VoxelCoord> vertices)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        if (vertices.Count < 4)
        {
            throw new ArgumentException("a closed 3D loop needs at least 4 vertices", nameof(vertices));
        }

        var occupied = new HashSet<VoxelCoord>();
        for (var s = 0; s < vertices.Count; s++)
        {
            var a = vertices[s];
            var b = vertices[(s + 1) % vertices.Count];
            var du = b.U - a.U;
            var dv = b.V - a.V;
            var dw = b.W - a.W;
            var axisCount = (du != 0 ? 1 : 0) + (dv != 0 ? 1 : 0) + (dw != 0 ? 1 : 0);
            if (axisCount != 1)
            {
                throw new InvalidOperationException($"segment {s} from {a} to {b} is not strictly axis-aligned");
            }

            var steps = Math.Abs(du) + Math.Abs(dv) + Math.Abs(dw);
            var su = Math.Sign(du);
            var sv = Math.Sign(dv);
            var sw = Math.Sign(dw);
            var startK = s == 0 ? 0 : 1;
            var endK = s == vertices.Count - 1 ? steps - 1 : steps;
            for (var k = startK; k <= endK; k++)
            {
                var coord = new VoxelCoord(a.U + (su * k), a.V + (sv * k), a.W + (sw * k));
                if (!occupied.Add(coord))
                {
                    throw new InvalidOperationException($"3D lattice self-intersection at voxel {coord}");
                }
            }
        }

        return new CubicLattice3D(occupied);
    }

    /// <summary>
    /// Builds a 3-fold rotationally symmetric cubic trefoil knot on <c>[0..n]^3</c> generated by
    /// <c>dom = [[0, a, b], [n, a, b], [n, a, 0], [n, b, 0]]</c> under <c>T(u, v, w) = (v, w, u)</c>.
    /// </summary>
    public static CubicLattice3D CyclicTrefoil(int n, int a, int b)
    {
        VoxelCoord[] domain =
        [
            new(0, a, b),
            new(n, a, b),
            new(n, a, 0),
            new(n, b, 0),
        ];

        var vertices = new List<VoxelCoord>(12);
        vertices.AddRange(domain);
        foreach (var p in domain)
        {
            vertices.Add(p.CyclicPermute());
        }

        foreach (var p in domain)
        {
            vertices.Add(p.CyclicPermute().CyclicPermute());
        }

        return FromClosedLoop(vertices);
    }

    /// <summary>Expands one fundamental-domain crossing shadow into all 3 cyclic images under <c>T(u,v,w)=(v,w,u)</c>.</summary>
    public static IReadOnlyList<CrossingShadowSpec> ExpandCyclicShadows(IReadOnlyList<CrossingShadowSpec> fundamentalShadows)
    {
        ArgumentNullException.ThrowIfNull(fundamentalShadows);
        var expanded = new List<CrossingShadowSpec>(fundamentalShadows.Count * 3);
        foreach (var spec in fundamentalShadows)
        {
            var voxel = spec.AttachVoxel;
            var normal = spec.NormalKey;
            var poly = spec.Polygon3D.ToArray();
            var dark = spec.DarkPoint3D;
            var clear = spec.ClearPoint3D;
            for (var k = 0; k < 3; k++)
            {
                expanded.Add(new CrossingShadowSpec(voxel, normal, poly.ToArray(), dark, clear, spec.MaxOpacity));
                voxel = voxel.CyclicPermute();
                normal = CycleNormal(normal);
                for (var i = 0; i < poly.Length; i++)
                {
                    poly[i] = poly[i].CyclicPermute();
                }

                dark = dark.CyclicPermute();
                clear = clear.CyclicPermute();
            }
        }

        return expanded;
    }

    /// <summary>
    /// Exports the exterior surface of this lattice as a manifold Wavefront <c>.obj</c> mesh. Where the surface only
    /// touches itself at a point, each fan of faces gets its own copy of that vertex, so every vertex link is one cycle.
    /// </summary>
    /// <exception cref="InvalidOperationException">Two voxels touch along an edge only, which no vertex split can make printable.</exception>
    public string ExportObj(string headerComment = "Rig.Image.Synthesis CubicLattice3D manifold mesh")
    {
        var faces = new List<VoxelCoord[]>();
        foreach (var v in _voxels.OrderBy(c => c.U).ThenBy(c => c.V).ThenBy(c => c.W))
        {
            foreach (var (_, dx, dy, dz, _, corners) in FaceDefs)
            {
                if (!_voxels.Contains(new VoxelCoord(v.U + dx, v.V + dy, v.W + dz)))
                {
                    faces.Add(Array.ConvertAll(corners, c => new VoxelCoord(v.U + (int)c.X, v.V + (int)c.Y, v.W + (int)c.Z)));
                }
            }
        }

        var facesByEdge = FacesByEdge(faces);
        var vertices = new List<Vec3>();
        var indices = new int[faces.Count][];
        for (var f = 0; f < faces.Count; f++)
        {
            indices[f] = new int[4];
        }

        var pending = new Stack<int>();
        for (var f = 0; f < faces.Count; f++)
        {
            for (var c = 0; c < 4; c++)
            {
                if (indices[f][c] != 0)
                {
                    continue;
                }

                // One vertex per fan: walk across the edges that meet at this point, claiming each face on the way round.
                var point = faces[f][c];
                vertices.Add(ToWorld(new Vec3(point.U, point.V, point.W)));
                pending.Push(f);
                while (pending.TryPop(out var face))
                {
                    var corner = Array.IndexOf(faces[face], point);
                    if (indices[face][corner] != 0)
                    {
                        continue;
                    }

                    indices[face][corner] = vertices.Count;
                    foreach (var neighbour in new[] { faces[face][(corner + 1) % 4], faces[face][(corner + 3) % 4] })
                    {
                        var (first, second) = facesByEdge[EdgeKey(point, neighbour)];
                        pending.Push(first == face ? second : first);
                    }
                }
            }
        }

        var sb = new StringBuilder(vertices.Count * 28);
        sb.Append("# ").Append(headerComment).Append('\n');
        foreach (var v in vertices)
        {
            sb.Append(CultureInfo.InvariantCulture, $"v {v.X:F4} {v.Y:F4} {v.Z:F4}\n");
        }

        foreach (var f in indices)
        {
            sb.Append(CultureInfo.InvariantCulture, $"f {f[0]} {f[1]} {f[2]} {f[3]}\n");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Projects the lattice through <paramref name="camera"/> in exact cubic-lattice painter's order, applies
    /// coplanar edge padding to eliminate hairline cracks, weaves in analytical crossing shadows, and emits all four SVG cuts plus the <c>.obj</c> mesh.
    /// </summary>
    public SvgSuite RenderSuite(
        PerspectiveCamera camera,
        CubicPalette palette,
        IReadOnlyList<CrossingShadowSpec>? shadows = null,
        double targetSpan = 685.0,
        double screenRotationDegrees = 0.0,
        double opticalShiftY = 0.0,
        double coplanarSeamPadding = 0.024,
        string backdrop = SvgCanvas.DefaultBackdrop)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(palette);

        var visibleFaces = new List<ProjectedFace>();
        foreach (var v in _voxels)
        {
            foreach (var (key, dx, dy, dz, normal, corners) in FaceDefs)
            {
                if (_voxels.Contains(new VoxelCoord(v.U + dx, v.V + dy, v.W + dz)))
                {
                    continue;
                }

                var centerW = ToWorld(new Vec3(v.U + 0.5 + (dx * 0.5), v.V + 0.5 + (dy * 0.5), v.W + 0.5 + (dz * 0.5)));
                var toCam = (camera.Eye - centerW).Normalized();
                if (Vec3.Dot(normal, toCam) <= 0.001)
                {
                    continue;
                }

                var depth = camera.Project(centerW).Depth;
                var pts3D = new Vec3[4];
                for (var i = 0; i < 4; i++)
                {
                    pts3D[i] = new Vec3(v.U + corners[i].X, v.V + corners[i].Y, v.W + corners[i].Z);
                }

                visibleFaces.Add(new ProjectedFace(v, key, pts3D, depth));
            }
        }

        var sx = Math.Sign(camera.Eye.X) is 0 ? 1 : Math.Sign(camera.Eye.X);
        var sy = Math.Sign(camera.Eye.Y) is 0 ? 1 : Math.Sign(camera.Eye.Y);
        var sz = Math.Sign(camera.Eye.Z) is 0 ? 1 : Math.Sign(camera.Eye.Z);
        visibleFaces.Sort((a, b) =>
        {
            var da = (a.Voxel.U * sx) + (a.Voxel.V * sy) + (a.Voxel.W * sz);
            var db = (b.Voxel.U * sx) + (b.Voxel.V * sy) + (b.Voxel.W * sz);
            if (da != db)
            {
                return da.CompareTo(db);
            }

            return b.Depth.CompareTo(a.Depth);
        });

        var rad = screenRotationDegrees * Math.PI / 180.0;
        var cosR = Math.Cos(rad);
        var sinR = Math.Sin(rad);
        (double X, double Y) RawProject(Vec3 latticePt)
        {
            var (px, py, _) = camera.Project(ToWorld(latticePt));
            return ((px * cosR) - (py * sinR), (px * sinR) + (py * cosR));
        }

        var minX = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var minY = double.PositiveInfinity;
        var maxY = double.NegativeInfinity;
        foreach (var f in visibleFaces)
        {
            foreach (var p in f.Corners3D)
            {
                var (x, y) = RawProject(p);
                if (x < minX)
                {
                    minX = x;
                }

                if (x > maxX)
                {
                    maxX = x;
                }

                if (y < minY)
                {
                    minY = y;
                }

                if (y > maxY)
                {
                    maxY = y;
                }
            }
        }

        var span = Math.Max(maxX - minX, maxY - minY);
        var scale = targetSpan / span;
        var cx0 = (minX + maxX) / 2.0;
        var cy0 = (minY + maxY) / 2.0;
        Point ToScreen(Vec3 latticePt)
        {
            var (x, y) = RawProject(latticePt);
            return new Point(512.0 + ((x - cx0) * scale), 512.0 + opticalShiftY + ((y - cy0) * scale));
        }

        var faceSet = new HashSet<(string, VoxelCoord)>(visibleFaces.Select(f => (f.NormalKey, f.Voxel)));
        var shadowsByFace = new Dictionary<(string, VoxelCoord), List<(Point[] Pts, SvgLinearGradient Grad)>>();
        var gradients = new List<SvgLinearGradient>
        {
            new("c-top", 200, 200, 820, 820, palette.TopStops),
            new("c-left", 200, 200, 820, 820, palette.LeftStops),
            new("c-right", 200, 200, 820, 820, palette.RightStops),
        };

        var shadowId = 0;
        if (shadows is not null)
        {
            foreach (var s in shadows)
            {
                var id = $"sh-{++shadowId}";
                var pDark = ToScreen(s.DarkPoint3D);
                var pClear = ToScreen(s.ClearPoint3D);
                var midAlpha = Math.Round(s.MaxOpacity * 0.44, 3);
                var grad = new SvgLinearGradient(
                    id,
                    pDark.X,
                    pDark.Y,
                    pClear.X,
                    pClear.Y,
                    [
                        new SvgGradientStop(0, palette.ShadowColor, s.MaxOpacity),
                        new SvgGradientStop(45, palette.ShadowColor, midAlpha),
                        new SvgGradientStop(100, palette.ShadowColor, 0.0),
                    ]);
                gradients.Add(grad);

                var pts = s.Polygon3D.Select(ToScreen).ToArray();
                var key = (s.NormalKey, s.AttachVoxel);
                if (!shadowsByFace.TryGetValue(key, out var list))
                {
                    list = [];
                    shadowsByFace[key] = list;
                }

                list.Add((pts, grad));
            }
        }

        var polygons = new List<SvgPolygon>(visibleFaces.Count + shadowId);
        foreach (var f in visibleFaces)
        {
            var padded = PadCoplanarFace(f, faceSet, coplanarSeamPadding);
            var pts2D = padded.Select(ToScreen).ToArray();
            var (fill, favFill, monoOp) = f.NormalKey switch
            {
                "+w" => ("url(#c-top)", palette.FaviconTop, 1.0),
                "+v" => ("url(#c-left)", palette.FaviconLeft, 0.68),
                _ => ("url(#c-right)", palette.FaviconRight, 0.40),
            };
            polygons.Add(new SvgPolygon(pts2D, fill, MonoOpacity: monoOp, FaviconFill: favFill));

            if (shadowsByFace.TryGetValue((f.NormalKey, f.Voxel), out var attached))
            {
                foreach (var (sPts, sGrad) in attached)
                {
                    polygons.Add(new SvgPolygon(sPts, $"url(#{sGrad.Id})", MonoOpacity: null));
                }
            }
        }

        return SvgCanvas.EmitSuite(polygons, gradients, backdrop, objMesh: ExportObj());
    }

    private static Dictionary<(VoxelCoord A, VoxelCoord B), (int First, int Second)> FacesByEdge(List<VoxelCoord[]> faces)
    {
        var byEdge = new Dictionary<(VoxelCoord A, VoxelCoord B), (int First, int Second)>();
        for (var f = 0; f < faces.Count; f++)
        {
            for (var c = 0; c < 4; c++)
            {
                var edge = EdgeKey(faces[f][c], faces[f][(c + 1) % 4]);
                if (!byEdge.TryGetValue(edge, out var pair))
                {
                    byEdge[edge] = (f, -1);
                }
                else if (pair.Second < 0)
                {
                    byEdge[edge] = (pair.First, f);
                }
                else
                {
                    throw new InvalidOperationException($"3D lattice is not manifold: voxels touch only along the edge {edge.A} to {edge.B}");
                }
            }
        }

        return byEdge;
    }

    private static (VoxelCoord A, VoxelCoord B) EdgeKey(VoxelCoord a, VoxelCoord b) =>
        (a.U, a.V, a.W).CompareTo((b.U, b.V, b.W)) <= 0 ? (a, b) : (b, a);

    private Vec3 ToWorld(Vec3 latticePt) => latticePt - _centroid;

    private static Vec3[] PadCoplanarFace(ProjectedFace f, HashSet<(string, VoxelCoord)> faceSet, double eps)
    {
        bool HasNeighbor(int du, int dv, int dw) =>
            faceSet.Contains((f.NormalKey, new VoxelCoord(f.Voxel.U + du, f.Voxel.V + dv, f.Voxel.W + dw)));

        double u = f.Voxel.U;
        double v = f.Voxel.V;
        double w = f.Voxel.W;
        return f.NormalKey switch
        {
            "+w" =>
            [
                new(u - (HasNeighbor(-1, 0, 0) ? eps : 0), v - (HasNeighbor(0, -1, 0) ? eps : 0), w + 1),
                new(u + 1 + (HasNeighbor(1, 0, 0) ? eps : 0), v - (HasNeighbor(0, -1, 0) ? eps : 0), w + 1),
                new(u + 1 + (HasNeighbor(1, 0, 0) ? eps : 0), v + 1 + (HasNeighbor(0, 1, 0) ? eps : 0), w + 1),
                new(u - (HasNeighbor(-1, 0, 0) ? eps : 0), v + 1 + (HasNeighbor(0, 1, 0) ? eps : 0), w + 1),
            ],
            "+v" =>
            [
                new(u - (HasNeighbor(-1, 0, 0) ? eps : 0), v + 1, w + 1 + (HasNeighbor(0, 0, 1) ? eps : 0)),
                new(u + 1 + (HasNeighbor(1, 0, 0) ? eps : 0), v + 1, w + 1 + (HasNeighbor(0, 0, 1) ? eps : 0)),
                new(u + 1 + (HasNeighbor(1, 0, 0) ? eps : 0), v + 1, w - (HasNeighbor(0, 0, -1) ? eps : 0)),
                new(u - (HasNeighbor(-1, 0, 0) ? eps : 0), v + 1, w - (HasNeighbor(0, 0, -1) ? eps : 0)),
            ],
            "+u" =>
            [
                new(u + 1, v - (HasNeighbor(0, -1, 0) ? eps : 0), w + 1 + (HasNeighbor(0, 0, 1) ? eps : 0)),
                new(u + 1, v - (HasNeighbor(0, -1, 0) ? eps : 0), w - (HasNeighbor(0, 0, -1) ? eps : 0)),
                new(u + 1, v + 1 + (HasNeighbor(0, 1, 0) ? eps : 0), w - (HasNeighbor(0, 0, -1) ? eps : 0)),
                new(u + 1, v + 1 + (HasNeighbor(0, 1, 0) ? eps : 0), w + 1 + (HasNeighbor(0, 0, 1) ? eps : 0)),
            ],
            _ => f.Corners3D,
        };
    }

    private static string CycleNormal(string normalKey) => normalKey switch
    {
        "+w" => "+v",
        "+v" => "+u",
        "+u" => "+w",
        _ => throw new ArgumentOutOfRangeException(nameof(normalKey), normalKey, "expected +w, +v, or +u"),
    };

    private sealed record ProjectedFace(VoxelCoord Voxel, string NormalKey, Vec3[] Corners3D, double Depth);
}
