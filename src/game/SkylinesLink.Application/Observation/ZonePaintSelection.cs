using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Observation
{
    public sealed class ZonePaintSelection
    {
        private readonly Point[] points;

        private ZonePaintSelection(ZonePaintQuery query, Point[] points, double minX, double minZ, double maxX, double maxZ)
        {
            this.points = points;
            InstanceId = query.Scope.InstanceId;
            Generation = query.Scope.Generation;
            TargetId = query.Target?.Id;
            TargetPrefabIndex = query.Target == null ? 0 : (int)query.Target.Prefab.Index;
            TargetPrefabVersion = query.Target == null ? 0 : (int)query.Target.Prefab.Version;
            Overwrite = TargetId.HasValue && query.Overwrite.HasValue && query.Overwrite.Value;
            MinX = minX; MinZ = minZ; MaxX = maxX; MaxZ = maxZ;
        }

        public string InstanceId { get; }
        public string Generation { get; }
        public long? TargetId { get; }
        public int TargetPrefabIndex { get; }
        public int TargetPrefabVersion { get; }
        public bool Overwrite { get; }
        public double MinX { get; }
        public double MinZ { get; }
        public double MaxX { get; }
        public double MaxZ { get; }
        internal IReadOnlyList<Point> Vertices => points;

        public static ZonePaintSelection? Create(ZonePaintQuery query)
        {
            int count = query.Points.Count;
            var points = new Point[count];
            var seen = new HashSet<Point>();
            double minX = double.PositiveInfinity, minZ = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxZ = double.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                var point = new Point(query.Points[i].X, query.Points[i].Z);
                if (!seen.Add(point)) return null;
                points[i] = point;
                minX = Math.Min(minX, point.X); minZ = Math.Min(minZ, point.Z);
                maxX = Math.Max(maxX, point.X); maxZ = Math.Max(maxZ, point.Z);
            }
            if (maxX - minX > ZoneReadBroker.MaximumSpan || maxZ - minZ > ZoneReadBroker.MaximumSpan) return null;

            double twiceArea = 0;
            for (int i = 0; i < count; i++)
            {
                Point a = points[i], b = points[(i + 1) % count], c = points[(i + 2) % count];
                twiceArea += Cross(points[0], a, b);
                // Adjacent edges may continue straight, but may not retrace one another.
                if (Cross(a, b, c) == 0 && (a.X - b.X) * (c.X - b.X) + (a.Z - b.Z) * (c.Z - b.Z) > 0) return null;
                for (int j = i + 2; j < count; j++)
                {
                    if (i == 0 && j == count - 1) continue;
                    if (Intersects(a, b, points[j], points[(j + 1) % count])) return null;
                }
            }
            return twiceArea == 0 ? null : new ZonePaintSelection(query, points, minX, minZ, maxX, maxZ);
        }

        public bool Contains(double x, double z)
        {
            if (x < MinX || x > MaxX || z < MinZ || z > MaxZ) return false;
            var point = new Point(x, z);
            bool inside = false;
            for (int i = 0; i < points.Length; i++)
            {
                var a = points[i];
                var b = points[(i + 1) % points.Length];
                double side = Cross(a, b, point);
                if (side == 0 && OnSegment(a, b, point)) return true;
                if ((a.Z > z) != (b.Z > z) && (side > 0) == (b.Z > a.Z)) inside = !inside;
            }
            return inside;
        }

        public string Decide(long? before, bool visible, bool occupied, bool blocked, bool overridden, bool updating)
        {
            if (updating) return "updating";
            if (!visible) return "hidden";
            if (blocked) return "blocked";
            if (overridden) return "overridden";
            if (before == TargetId) return "alreadyMatches";
            if (occupied) return "occupied";
            return before.HasValue && TargetId.HasValue && !Overwrite ? "preserveExisting" : "changeCandidate";
        }

        public void FinishAssessment(ZonePaintPreflightV2Assessment result)
        {
            result.CandidateVersion = null;
            if (result.PartialReason != null) return;
            var cells = result.Cells;
            cells.Sort(CompareCells);
            bool hasChange = false;
            for (int i = 0; i < cells.Count; i++)
            {
                if (i != 0 && CompareCells(cells[i - 1], cells[i]) == 0)
                {
                    result.PartialReason = "SOURCE_INCOMPLETE";
                    return;
                }
                hasChange |= cells[i].Decision == "changeCandidate";
            }
            if (!hasChange) return;
            result.CandidateVersion = Fingerprint(cells);
        }

        internal string IntentFingerprint() => Fingerprint(null);

        public ZonePaintQuery ToQuery()
        {
            var shape = new List<ZonePaintQueryPointsItem>(points.Length);
            foreach (var point in points) shape.Add(new ZonePaintQueryPointsItem { X = point.X, Z = point.Z });
            return new ZonePaintQuery {
                Scope = new ZonePaintQueryScope { InstanceId = InstanceId, Generation = Generation },
                Points = shape,
                Target = TargetId is long id ? new ZonePaintQueryTarget {
                    Id = id, Prefab = new ZonePaintQueryTargetPrefab { Index = TargetPrefabIndex, Version = TargetPrefabVersion }
                } : null,
                Overwrite = new Optional<bool>(Overwrite)
            };
        }

        private string Fingerprint(List<ZonePaintPreflightV2AssessmentCellsItem>? cells)
        {
            // One bounded buffer, with fixed-width numbers and length-prefixed text.
            var bytes = new byte[96 + Encoding.UTF8.GetByteCount(InstanceId) + points.Length * 16 + (cells?.Count ?? 0) * 80];
            int position = 0;
            WriteText(cells == null ? "SkylinesLink/zone-paint-selection/1" : "SkylinesLink/zone-paint-candidate/1");
            WriteText(InstanceId);
            WriteText(Generation);
            WriteInt((int)(TargetId ?? 0));
            WriteInt(TargetPrefabIndex);
            WriteInt(TargetPrefabVersion);
            bytes[position++] = Overwrite ? (byte)1 : (byte)0;
            WriteInt(points.Length);
            foreach (var point in points)
            {
                WriteCoordinate(point.X);
                WriteCoordinate(point.Z);
            }
            WriteInt(cells?.Count ?? 0);
            if (cells != null)
            {
                foreach (var cell in cells)
                {
                    WriteInt((int)cell.Block.Index);
                    WriteInt((int)cell.Block.Version);
                    WriteInt((int)cell.Row);
                    WriteInt((int)cell.Column);
                    WriteCoordinate(cell.X);
                    WriteCoordinate(cell.Z);
                    WriteCoordinate(cell.DirectionX);
                    WriteCoordinate(cell.DirectionZ);
                    WriteInt((int)(cell.Before ?? 0));
                    WriteText(cell.Decision);
                }
            }
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(bytes, 0, position))
                .Replace("-", "").ToLowerInvariant();

            void WriteInt(int value)
            {
                for (int shift = 0; shift < 32; shift += 8)
                    bytes[position++] = unchecked((byte)(value >> shift));
            }

            void WriteCoordinate(double value)
            {
                // Signed zero selects the same location.
                long bits = BitConverter.DoubleToInt64Bits(value == 0 ? 0 : value);
                for (int shift = 0; shift < 64; shift += 8)
                    bytes[position++] = unchecked((byte)(bits >> shift));
            }

            void WriteText(string text)
            {
                int length = Encoding.UTF8.GetBytes(text, 0, text.Length, bytes, position + sizeof(int));
                WriteInt(length);
                position += length;
            }
        }

        private static int CompareCells(ZonePaintPreflightV2AssessmentCellsItem a, ZonePaintPreflightV2AssessmentCellsItem b) =>
            (a.Block.Index, a.Block.Version, a.Row, a.Column).CompareTo((b.Block.Index, b.Block.Version, b.Row, b.Column));

        internal bool SameSelection(ZonePaintSelection other)
        {
            if (points.Length != other.points.Length ||
                !SameTarget(other.TargetId, other.TargetPrefabIndex, other.TargetPrefabVersion, other.Overwrite)) return false;
            for (int i = 0; i < points.Length; i++)
                if (!points[i].Equals(other.points[i])) return false;
            return true;
        }

        internal bool SameTarget(long? id, long index, long version, bool overwrite) =>
            TargetId == id && TargetPrefabIndex == index && TargetPrefabVersion == version && Overwrite == overwrite;

        private static bool Intersects(Point a, Point b, Point c, Point d)
        {
            double abc = Cross(a, b, c), abd = Cross(a, b, d), cda = Cross(c, d, a), cdb = Cross(c, d, b);
            return abc == 0 && OnSegment(a, b, c) || abd == 0 && OnSegment(a, b, d) ||
                cda == 0 && OnSegment(c, d, a) || cdb == 0 && OnSegment(c, d, b) ||
                Opposite(abc, abd) && Opposite(cda, cdb);
        }

        private static bool Opposite(double a, double b) => a < 0 && b > 0 || a > 0 && b < 0;
        private static bool OnSegment(Point a, Point b, Point p) => p.X >= Math.Min(a.X, b.X) && p.X <= Math.Max(a.X, b.X) &&
            p.Z >= Math.Min(a.Z, b.Z) && p.Z <= Math.Max(a.Z, b.Z);
        private static double Cross(Point a, Point b, Point p) => (b.X - a.X) * (p.Z - a.Z) - (b.Z - a.Z) * (p.X - a.X);

        internal readonly struct Point : IEquatable<Point>
        {
            internal Point(double x, double z) { X = x; Z = z; }
            internal double X { get; }
            internal double Z { get; }
            public bool Equals(Point other) => X == other.X && Z == other.Z;
            public override bool Equals(object? other) => other is Point point && Equals(point);
            public override int GetHashCode() => unchecked(X.GetHashCode() * 397 ^ Z.GetHashCode());
        }
    }
}
