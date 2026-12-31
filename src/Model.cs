using System;
using System.Collections.Generic;
using System.Numerics;

namespace Aviation;

// Colours are resolved to cells of the game's own palette when the mesh is created.
public enum Paint { Team, Cloth, Wood, DarkWood, Stone, Metal, Gold, Burnt }

// Plain geometry without any game calls, so the shapes can be checked outside the game.
public sealed class Shape
{
    public readonly List<Vector3> Points = new();
    public readonly List<Paint> Paints = new();
    public readonly List<int> Triangles = new();
    public Vector3 Offset;

    void Face(Vector3 inside, Paint paint, params Vector3[] p)
    {
        var normal = Vector3.Cross(p[1] - p[0], p[2] - p[0]);
        if (normal.LengthSquared() < 1e-10f && p.Length > 3) normal = Vector3.Cross(p[2] - p[0], p[3] - p[0]);
        var middle = Vector3.Zero;
        foreach (var v in p) middle += v / p.Length;
        if (Vector3.Dot(normal, middle - inside) < 0) Array.Reverse(p); // Unity: clockwise seen from outside
        int at = Points.Count;
        foreach (var v in p) { Points.Add(v + Offset); Paints.Add(paint); }
        for (int i = 2; i < p.Length; i++) { Triangles.Add(at); Triangles.Add(at + i - 1); Triangles.Add(at + i); }
    }

    // Eight corners: 0-3 is one end, 4-7 the other, in the same order.
    void Hull(Vector3[] c, Paint paint)
    {
        var mid = Vector3.Zero;
        foreach (var v in c) mid += v / 8f;
        Face(mid, paint, c[0], c[1], c[2], c[3]);
        Face(mid, paint, c[4], c[5], c[6], c[7]);
        for (int i = 0; i < 4; i++) { int j = (i + 1) % 4; Face(mid, paint, c[i], c[j], c[j + 4], c[i + 4]); }
    }

    public void Box(Vector3 centre, Vector3 size, Paint paint, float topScale = 1f)
    {
        var h = size / 2f;
        var c = new Vector3[8];
        for (int e = 0; e < 2; e++)
            for (int i = 0; i < 4; i++)
            {
                float s = e == 0 ? 1f : topScale;
                c[e * 4 + i] = centre + new Vector3((i is 0 or 3 ? -h.X : h.X) * s, e == 0 ? -h.Y : h.Y, (i < 2 ? -h.Z : h.Z) * s);
            }
        Hull(c, paint);
    }

    // Another shape in one single colour, moved into place.
    public void Add(Shape other, Matrix4x4 place, Paint paint)
    {
        int at = Points.Count;
        foreach (var p in other.Points) { Points.Add(Vector3.Transform(p, place)); Paints.Add(paint); }
        foreach (int i in other.Triangles) Triangles.Add(at + i);
    }

    // A plain ball without hoops and ropes.
    public void Hull(Vector3 centre, float radius, float half, int around, int along, Paint paint)
    {
        Vector3 At(int i, int j)
        {
            double u = Math.PI * i / along, v = 2 * Math.PI * (j + (i % 2) * 0.5) / around;
            float r = radius * (float)Math.Sin(u);
            return centre + new Vector3(r * (float)Math.Cos(v), r * (float)Math.Sin(v), -half * (float)Math.Cos(u));
        }
        for (int i = 0; i < along; i++)
            for (int j = 0; j < around; j++)
            {
                if (i > 0) Face(centre, paint, At(i, j), At(i, j + 1), At(i + 1, j));
                if (i < along - 1) Face(centre, paint, At(i + 1, j), At(i + 1, j + 1), At(i, j + 1));
            }
    }

    // Four corners in one plane, given some thickness.
    public void Sheet(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float thick, Paint paint)
    {
        var n = Vector3.Normalize(Vector3.Cross(b - a, c - a)) * (thick / 2f);
        Hull(new[] { a - n, b - n, c - n, d - n, a + n, b + n, c + n, d + n }, paint);
    }

    public void Beam(Vector3 a, Vector3 b, float thick, Paint paint)
    {
        var d = Vector3.Normalize(b - a);
        var side = Vector3.Normalize(Vector3.Cross(d, Math.Abs(d.Y) > 0.95f ? Vector3.UnitX : Vector3.UnitY));
        var up = Vector3.Cross(side, d);
        float t = thick / 2f;
        var c = new Vector3[8];
        for (int e = 0; e < 2; e++)
        {
            var o = e == 0 ? a : b;
            c[e * 4] = o - side * t - up * t; c[e * 4 + 1] = o + side * t - up * t;
            c[e * 4 + 2] = o + side * t + up * t; c[e * 4 + 3] = o - side * t + up * t;
        }
        Hull(c, paint);
    }

    // Cigar-shaped hull along Z: cloth panels, hoops and a net of ropes over them.
    public void Hull(Vector3 centre, float radius, float half, int around, int along)
    {
        Vector3 At(double i, double j, float lift = 0)
        {
            double u = Math.PI * i / along, v = 2 * Math.PI * (j + 0.5) / around;
            float r = radius * (float)Math.Pow(Math.Sin(u), 0.72) + lift;
            return centre + new Vector3(r * (float)Math.Cos(v), r * (float)Math.Sin(v), -(half + lift) * (float)Math.Cos(u));
        }
        for (int i = 0; i < along; i++)
            for (int j = 0; j < around; j++)
            {
                // wide coloured stripes, a full coloured band around the middle, plain caps
                bool band = i == along / 2 || i == along / 2 - 1;
                var paint = i == 0 || i == along - 1 ? Paint.DarkWood : i == 1 || i == along - 2 || band || j / 2 % 2 == 0 ? Paint.Team : Paint.Cloth;
                if (i == 0) Face(centre, paint, At(0, j), At(1, j), At(1, j + 1));
                else if (i == along - 1) Face(centre, paint, At(i, j), At(along, j), At(i, j + 1));
                else Face(centre, paint, At(i, j), At(i + 1, j), At(i + 1, j + 1), At(i, j + 1));
            }
        foreach (double i in new[] { 1, along / 2 - 1.0, along / 2 + 1.0, along - 1 }) // hoops
            for (int j = 0; j < around; j++) Beam(At(i, j, 0.012f), At(i, j + 1, 0.012f), 0.05f, Paint.Gold);
        for (int j = 0; j < around; j += 2) // ropes from nose to tail
            for (int i = 1; i < along - 1; i++) Beam(At(i, j, 0.012f), At(i + 1, j, 0.012f), 0.03f, Paint.DarkWood);
        Beam(At(0, 0), centre + new Vector3(0, 0, -half - 0.16f), 0.07f, Paint.Metal);
        Beam(At(along, 0), centre + new Vector3(0, 0, half + 0.22f), 0.09f, Paint.Gold);
    }
}

public static class Shapes
{
    const float HullRadius = 0.66f, HullHalf = 1.5f;
    static readonly Vector3 HullCentre = new(0, 1.94f, 0);
    static float RadiusAt(float z) => HullRadius * (float)Math.Pow(Math.Sqrt(1 - z * z / (HullHalf * HullHalf)), 0.72);

    // Forward is +Z. The game's ships have their centre half a tile to the left of their origin.
    // Parts meet edge to edge; nothing shares a surface with another part, or it would flicker in the game.
    public static Shape Airship(bool wreck = false)
    {
        var s = new Shape { Offset = new Vector3(-0.5f, 0, 0) };
        if (!wreck) s.Hull(HullCentre, HullRadius, HullHalf, 16, 12);
        if (!wreck) foreach (var (dx, dy) in new[] { (1f, 0f), (-1f, 0f), (0f, 1f), (0f, -1f) }) // tail fins: cloth in a frame
        {
            Vector3 P(float r, float z) => HullCentre + new Vector3(dx * r, dy * r, z);
            Vector3 On(float z) => P(RadiusAt(z) * 0.95f, z); // just under the cloth
            var (a0, a1, a2, a3) = (On(-1.33f), P(0.85f, -1.45f), P(0.85f, -1.12f), On(-0.78f));
            s.Sheet(a0, a1, a2, a3, 0.03f, Paint.Team);
            s.Beam(a0, a1, 0.06f, Paint.DarkWood); s.Beam(a1, a2, 0.06f, Paint.DarkWood); s.Beam(a2, a3, 0.06f, Paint.DarkWood);
        }

        // gondola: floor planks, hull below, two rows of side planks standing on the floor, rail on top
        for (int i = 0; i < 5; i++) s.Box(new Vector3((i - 2) * 0.212f, 0.1f, 0), new Vector3(0.212f, 0.1f, 2.16f), i % 2 == 0 ? Paint.Wood : Paint.DarkWood);
        s.Box(new Vector3(0, -0.02f, 0), new Vector3(0.7f, 0.14f, 1.9f), Paint.DarkWood);
        s.Box(new Vector3(0, -0.13f, 0), new Vector3(0.16f, 0.08f, 1.7f), Paint.Wood);
        for (int row = 0; row < 2; row++)
        {
            var paint = row == 0 ? Paint.DarkWood : Paint.Wood; float y = 0.21f + row * 0.12f;
            foreach (int k in new[] { -1, 1 })
            {
                s.Box(new Vector3(k * 0.5f, y, 0), new Vector3(0.06f, 0.12f, 2.16f), paint);
            }
            s.Box(new Vector3(0, y, -1.05f), new Vector3(0.94f, 0.12f, 0.06f), paint); // the bow stays open for the ramp
        }
        s.Box(new Vector3(0, 0.415f, -1.05f), new Vector3(0.9f, 0.05f, 0.1f), Paint.Gold);
        foreach (int k in new[] { -1, 1 })
        {
            s.Box(new Vector3(k * 0.5f, 0.415f, 0), new Vector3(0.1f, 0.05f, 2.2f), Paint.Gold);
            for (int i = 0; i < 4; i++) s.Box(new Vector3(k * 0.545f, 0.265f, -0.9f + i * 0.6f), new Vector3(0.03f, 0.23f, 0.08f), Paint.DarkWood); // ribs

            // ropes from the rail to the hull's surface
            var ends = new List<Vector3>(); var starts = new List<Vector3>();
            foreach (float z in new[] { -1f, -0.5f, 0f, 0.5f, 1f })
            {
                double down = 33.75 / 180 * Math.PI; float r = RadiusAt(z);
                starts.Add(new Vector3(k * 0.5f, 0.44f, z));
                ends.Add(HullCentre + new Vector3(k * r * (float)Math.Cos(down), -r * (float)Math.Sin(down), z));
            }
            for (int i = 0; i < 5; i++) s.Beam(starts[i], wreck ? Vector3.Lerp(starts[i], ends[i], 0.2f + (i * 2 + k + 1) % 5 * 0.09f) : ends[i], 0.035f, Paint.DarkWood);

            foreach (float z in new[] { -0.6f, 0f, 0.6f }) // sandbags hang free of the side
            {
                s.Beam(new Vector3(k * 0.555f, 0.41f, z), new Vector3(k * 0.64f, 0.33f, z), 0.02f, Paint.DarkWood);
                s.Box(new Vector3(k * 0.64f, 0.24f, z), new Vector3(0.13f, 0.18f, 0.13f), Paint.Cloth, 0.6f);
            }
            s.Box(new Vector3(k * 0.3f, 0.52f, -1.05f), new Vector3(0.04f, 0.16f, 0.04f), Paint.DarkWood); // lanterns
            s.Box(new Vector3(k * 0.3f, 0.67f, -1.05f), new Vector3(0.12f, 0.14f, 0.12f), Paint.Gold);
        }
        // engine behind the stern, the deck stays free for the soldiers
        s.Box(new Vector3(0, 0.27f, -1.21f), new Vector3(0.32f, 0.26f, 0.22f), Paint.Metal);
        s.Box(new Vector3(0.09f, 0.5f, -1.21f), new Vector3(0.08f, 0.2f, 0.08f), Paint.Metal);
        s.Box(new Vector3(0, 0.27f, -1.36f), new Vector3(0.09f, 0.09f, 0.08f), Paint.Metal);
        return s;
    }

    // Door of the gondola and ramp in one: stands upright on its hinge in flight, folds forward to the ground.
    public static readonly Vector3 RampHinge = new(-0.5f, 0.17f, 1.045f);
    public static Shape Ramp()
    {
        var s = new Shape();
        for (int i = 0; i < 5; i++) s.Box(new Vector3(0, 0.06f + i * 0.12f, 0), new Vector3(0.8f, 0.12f, 0.05f), i % 2 == 0 ? Paint.DarkWood : Paint.Wood);
        foreach (int k in new[] { -1, 1 }) s.Box(new Vector3(k * 0.425f, 0.3f, 0), new Vector3(0.05f, 0.6f, 0.08f), Paint.Gold);
        for (int i = 0; i < 3; i++) s.Box(new Vector3(0, 0.12f + i * 0.18f, -0.035f), new Vector3(0.7f, 0.03f, 0.02f), Paint.Gold); // treads
        return s;
    }

    // Its own object, so that it can spin around this point.
    public static readonly Vector3 PropellerHub = new(-0.5f, 0.27f, -1.44f);
    public static Shape Propeller()
    {
        var s = new Shape();
        foreach (int k in new[] { -1, 1 })
        {
            s.Box(new Vector3(k * 0.24f, 0, 0), new Vector3(0.32f, 0.11f, 0.03f), Paint.Wood);
            s.Box(new Vector3(0, k * 0.24f, 0), new Vector3(0.11f, 0.32f, 0.03f), Paint.Wood);
        }
        s.Box(Vector3.Zero, new Vector3(0.16f, 0.16f, 0.08f), Paint.Gold);
        return s;
    }

    public const float DeckHeight = 1.9f;
    public const float MooredAt = DeckHeight + 0.19f; // the keel just above the deck

    // The game shows a destroyed building as itself, burnt to one dark colour. So this is the same tower, with the bare
    // gondola lying askew on its deck: the balloon has burnt away and the ropes are torn.
    public static Shape Ruin()
    {
        var s = new Shape();
        s.Add(Tower(), Matrix4x4.Identity, Paint.Burnt);
        var middle = new Vector3(-0.5f, 0f, 0f); // the gondola's, seen from its own origin
        s.Add(Airship(true), Matrix4x4.CreateTranslation(-middle) * Matrix4x4.CreateRotationZ(0.16f) * Matrix4x4.CreateRotationX(-0.07f) * Matrix4x4.CreateRotationY(0.22f)
            * Matrix4x4.CreateTranslation(-0.5f, DeckHeight + 0.24f, -0.5f), Paint.Burnt);
        return s;
    }

    // Steel plates over the hull's sides and nose, shields along the gondola.
    public static Shape Armour()
    {
        var s = new Shape { Offset = new Vector3(-0.5f, 0, 0) };
        Vector3 On(double i, double j, float lift)
        {
            double u = Math.PI * i / 12, v = 2 * Math.PI * (j + 0.5) / 16;
            float r = HullRadius * (float)Math.Pow(Math.Sin(u), 0.72) + lift;
            return HullCentre + new Vector3(r * (float)Math.Cos(v), r * (float)Math.Sin(v), -(HullHalf + lift) * (float)Math.Cos(u));
        }
        const float up = 0.045f; const double gap = 0.09;
        // Around the lower half, where the arrows come from.
        for (int j = 8; j < 15; j++)
            for (int i = 2; i < 10; i++)
            {
                if (i is 5 or 6 || i < 5 && j == 11) continue; // the coloured band and the lower fin stay free
                s.Sheet(On(i + gap, j + gap / 2, up), On(i + 1 - gap, j + gap / 2, up), On(i + 1 - gap, j + 1 - gap / 2, up), On(i + gap, j + 1 - gap / 2, up), 0.03f, Paint.Stone);
            }
        for (int j = 0; j < 16; j++) // nose cap
            s.Sheet(On(10.1, j + 0.03, up), On(11.05, j + 0.03, up), On(11.05, j + 0.97, up), On(10.1, j + 0.97, up), 0.03f, Paint.Stone);
        foreach (int k in new[] { -1, 1 })
            foreach (float z in new[] { -0.82f, -0.3f, 0.3f, 0.82f })
            {
                s.Box(new Vector3(k * 0.585f, 0.3f, z), new Vector3(0.035f, 0.32f, 0.3f), Paint.Stone);
                s.Box(new Vector3(k * 0.61f, 0.3f, z), new Vector3(0.03f, 0.1f, 0.1f), Paint.Gold);
            }
        return s;
    }

    // A rough ball, for fire and smoke.
    public static Shape Puff(Paint paint)
    {
        var s = new Shape();
        s.Hull(Vector3.Zero, 0.5f, 0.5f, 6, 4, paint);
        return s;
    }

    public static Shape Scrap(Paint paint)
    {
        var s = new Shape();
        s.Sheet(new Vector3(-0.2f, 0, -0.16f), new Vector3(0.18f, 0.05f, -0.2f), new Vector3(0.22f, 0, 0.14f), new Vector3(-0.14f, -0.04f, 0.2f), 0.02f, paint);
        return s;
    }

    // The bare gondola around its own middle, burning.
    public static Shape Wreck()
    {
        var s = new Shape();
        s.Add(Airship(true), Matrix4x4.CreateTranslation(0.5f, -0.2f, 0), Paint.Burnt);
        return s;
    }

    // Points along +Z, its middle at the origin.
    public static Shape Arrow()
    {
        var s = new Shape();
        s.Box(Vector3.Zero, new Vector3(0.035f, 0.035f, 0.5f), Paint.Wood);
        s.Beam(new Vector3(0, 0, 0.25f), new Vector3(0, 0, 0.36f), 0.075f, Paint.Metal);
        s.Box(new Vector3(0, 0, -0.2f), new Vector3(0.14f, 0.012f, 0.12f), Paint.Cloth);
        s.Box(new Vector3(0, 0, -0.2f), new Vector3(0.012f, 0.14f, 0.12f), Paint.Cloth);
        return s;
    }

    // Mooring tower on 2x2 tiles, drawn around the middle of its footprint.
    public static Shape Tower()
    {
        var s = new Shape { Offset = new Vector3(-0.5f, 0, -0.5f) };
        s.Box(new Vector3(0, 0.05f, 0), new Vector3(1.75f, 0.14f, 1.75f), Paint.Stone, 0.95f);
        Vector3 Leg(int x, int z, float y) { float w = 0.68f - 0.13f * y / DeckHeight; return new Vector3(x * w, y, z * w); }
        var corners = new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) };
        for (int i = 0; i < 4; i++)
        {
            var (x, z) = corners[i]; var (x2, z2) = corners[(i + 1) % 4];
            s.Beam(Leg(x, z, 0.1f), Leg(x, z, DeckHeight - 0.05f), 0.13f, Paint.DarkWood);
            s.Beam(Leg(x, z, 0.95f), Leg(x2, z2, 0.95f), 0.08f, Paint.Wood);
            s.Beam(Leg(x, z, 0.95f), Leg(x2, z2, 1.8f), 0.06f, Paint.Wood);
            s.Beam(Leg(x2, z2, 0.95f), Leg(x, z, 1.8f), 0.06f, Paint.Wood);
        }
        s.Box(new Vector3(0, DeckHeight - 0.05f, 0), new Vector3(1.4f, 0.1f, 1.4f), Paint.Wood);
        foreach (var (x, z) in corners) s.Box(new Vector3(x * 0.66f, DeckHeight + 0.1f, z * 0.66f), new Vector3(0.09f, 0.24f, 0.09f), Paint.DarkWood);
        // hut below the deck
        s.Box(new Vector3(0, 0.38f, 0), new Vector3(0.8f, 0.55f, 0.8f), Paint.Cloth);
        s.Box(new Vector3(0, 0.77f, 0), new Vector3(1.0f, 0.26f, 1.0f), Paint.Team, 0.25f);
        s.Box(new Vector3(0, 0.3f, 0.41f), new Vector3(0.22f, 0.38f, 0.04f), Paint.DarkWood);
        // ladder and crates
        foreach (float x in new[] { -0.12f, 0.12f }) s.Beam(new Vector3(0.72f, 0.1f, x), new Vector3(0.62f, DeckHeight, x), 0.04f, Paint.DarkWood);
        for (int i = 1; i < 9; i++) { float y = 0.1f + i * 0.2f; float w = 0.72f - 0.1f * y / DeckHeight; s.Beam(new Vector3(w, y, -0.12f), new Vector3(w, y, 0.12f), 0.03f, Paint.Gold); }
        s.Box(new Vector3(-0.62f, 0.24f, 0.72f), new Vector3(0.24f, 0.24f, 0.24f), Paint.Wood);
        s.Box(new Vector3(-0.72f, 0.22f, 0.4f), new Vector3(0.2f, 0.2f, 0.2f), Paint.Gold);
        return s;
    }
}
