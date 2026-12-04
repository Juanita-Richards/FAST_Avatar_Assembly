using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using PlayStructure;

// Shared source of truth for OSC and BuildGrader.
public static class FASTSharedGrading
{
    public enum AlignmentSearch { GeometricProperty, ConnectedStructural }

    // Optional trace only: no effect on candidate selection or score calculation.
    public sealed class AlignmentCandidate
    {
        public AlignmentSearch search;
        public int candidateNumber, orientationIndex = -1;
        public int targetRotationIndex = -1, participantRotationIndex = -1;
        public int matchedCount, targetCount;
        public int propertyMatches, correctColors, correctConnectors, correctConnections;
        public float residual, scale = 1f;
        public bool improved, rejected, truncated;
        public Quaternion rotation;
        public Vector3 translation, targetPivotLocal, participantPivotLocal;
        public string targetPivotPath, participantPivotPath;
        public Vector3[] matchedParticipantLocal;
    }

    [Serializable] public class Pair
    {
        public BuildingPiece target, participant;
        public Vector3 targetPosition, originalParticipantPosition, alignedParticipantPosition;
        public Quaternion targetRotation, originalParticipantRotation, alignedParticipantRotation;
        public float positionError, orientationError, nextBestDistance;
        public bool positionCorrect, orientationCorrect, colorCorrect, connectorCorrect, ambiguous;
    }

    [Serializable] public class StructuralPair
    {
        public BuildingPiece target, participant;
        public float positionError;
        public float connectorRotationError;
    }

    [Serializable] public class Result
    {
        public int targetCount, participantCount, missing, extra;
        public int targetTubes, correctColors, targetConnectors, correctConnectors;
        public int correctPositions, correctOrientations;
        public int targetConnections, correctConnections;
        public float structuralAxisError;
        public bool structuralAxisCorrect, axisEvaluated;
        public int targetAxisCount, participantAxisCount;
        public Quaternion alignmentRotation = Quaternion.identity;
        public Vector3 alignmentTranslation;
        // Similarity fitted from the correspondences (co-alignment). 
        // coAlignmentApplied is false only when there were too few pairs to fit.
        public bool coAlignmentApplied;
        public bool coAlignmentRotated;
        public float coAlignmentScale = 1f;
        public float coAlignmentRotationDegrees;
        public Vector3 coAlignmentTranslation;
        public float coAlignmentResidualMax;
        public float coAlignmentResidualMean;
        public int coAlignmentIterations;
        public int coAlignmentPairs;
        public float targetUnit, participantUnit;
        public bool anchorAlignmentApplied;
        public string winningTargetAnchor, winningParticipantAnchor;
        public string winningTargetAnchorPath, winningParticipantAnchorPath;
        public int winningTargetAnchorInstanceID, winningParticipantAnchorInstanceID;
        public int winningTargetConnectorIndex, winningParticipantConnectorIndex;
        public int winningTargetChildIndex, winningParticipantChildIndex;
        public Vector3 winningTargetAnchorWorldPosition, winningParticipantAnchorWorldPosition;
        // The 24-seed index is debug-only; -1 for an official grade.
        public int winningOrientationIndex = -1, alignmentCandidatesEvaluated;
        public float alignmentResidualSum;
        public int structurallyMatchedPieces;
        // One connected structural alignment for every score.
        // geometricPositionMatches counts property pairs in that same frame.
        public int geometricPositionMatches, structuralMissing;
        public int structuralCandidatesEvaluated, structuralCandidatesTruncated, structuralWinningCandidateNumber;
        public int structuralTargetRotationIndex = -1, structuralParticipantRotationIndex = -1;
        public string structuralTargetAnchorPath, structuralParticipantAnchorPath;
        public Quaternion structuralAlignmentRotation = Quaternion.identity;
        public Vector3 structuralAlignmentTranslation;
        public float structuralAlignmentResidualSum;
        public List<StructuralPair> structuralMatches = new List<StructuralPair>();
        public bool unitsComparable;
        public List<Pair> matches = new List<Pair>();
        public List<string> connectionLog = new List<string>();
        public List<string> diagnosticLog = new List<string>();
        public float PositionPercent => Percent(correctPositions, targetCount);
        public float ColorPercent => Percent(correctColors, targetTubes);
        public float ConnectorPercent => Percent(correctConnectors, targetConnectors);
        public float OrientationPercent => Percent(correctOrientations, targetCount);
        public float ConnectionPercent => Percent(correctConnections, targetConnections);
    }

    [Serializable] public class Settings
    {
        public float normalizedPositionTolerance = 0.35f;
        public float orientationToleranceDegrees = 10f;
        public float axisToleranceDegrees = 10f;
        // Physical port recovery tolerance: fraction of the target grid step.
        [Range(0f, 0.1f)] public float connectionPortTolerance = 0.02f;
        [Range(0f, 45f)] public float connectionPortAngleTolerance = 10f;
        // Anchor search always searches rotations to make the structural score view-invariant.
        // Retained for compatibility with existing Unity serialized settings.
        public bool alignWholeBuildRotation = true;
        public float correspondenceAmbiguityThreshold = 0.03f;
        // Co-alignment: fit one similarity from the correspondences and score the
        // residual, so a rigid grid-phase offset between the two builds is absorbed
        // rather than counted against the participant piece by piece.
        public bool coAlignCorrespondences = true;
        public bool coAlignSolveRotation = true;
        [Range(0f, 2f)] public float coAlignScaleClamp = 0.25f;
        public int coAlignMaxIterations = 8;

        // Clamped on read so a bad inspector value degrades loudly rather than silently.
        public float PositionTolerance => Mathf.Max(0f, normalizedPositionTolerance);
        public float OrientationTolerance => Mathf.Clamp(orientationToleranceDegrees, 0f, 180f);
        public float AxisTolerance => Mathf.Clamp(axisToleranceDegrees, 0f, 180f);
        public float AmbiguityThreshold => Mathf.Max(0f, correspondenceAmbiguityThreshold);
        public float ScaleClamp => Mathf.Clamp(coAlignScaleClamp, 0f, 2f);
        public int CoAlignIterations => Mathf.Clamp(coAlignMaxIterations, 1, 32);
    }

    public static float Percent(int numerator, int denominator) => denominator > 0 ? 100f * numerator / denominator : 0f;
    public static bool Tube(BuildingPiece p) => p != null && p.pieceType == PieceType.PIPE;
    public static bool Connector(BuildingPiece p)
    {
        if (p == null) return false;
        switch (p.pieceType)
        {
            case PieceType.C_2WAY: case PieceType.C_ELBOW: case PieceType.C_TEE:
            case PieceType.C_3WAY: case PieceType.C_4WAY: case PieceType.C_5WAY: return true;
            default: return false;
        }
    }
    public static bool Gradable(BuildingPiece p) => Tube(p) || Connector(p);

    static List<BuildingPiece> Pieces(Transform root) => root.GetComponentsInChildren<BuildingPiece>(true)
        .Where(Gradable).OrderBy(p => HierarchyKey(p.transform, root), StringComparer.Ordinal).ToList();

    static string HierarchyKey(Transform t, Transform root)
    {
        var parts = new List<string>();
        while (t != null && t != root)
        {
            parts.Add(t.GetSiblingIndex().ToString("D6") + ":" + t.name);
            t = t.parent;
        }
        parts.Reverse();
        return string.Join("/", parts.ToArray());
    }

    // FAST scene layout: a build root (Target/Participant) with piece GameObjects
    // as direct children. The bracketed number is the zero-based CHILD index,
    // not the count of same-named connectors.
    // Example: Target/[0004]conn_3way = fifth direct child of Target.
    public static string AnchorHierarchyPath(Transform root, Transform connector)
    {
        if (root == null || connector == null) return "(unavailable)";
        if (connector.parent != root)
            return $"(NOT A DIRECT CHILD OF {root.name})/{connector.name}";
        return $"{root.name}/[{connector.GetSiblingIndex():D4}]{connector.name}";
    }

    static Vector3 Local(Transform root, BuildingPiece p) => root.InverseTransformPoint(p.transform.position);
    static Quaternion Rotation(Transform root, BuildingPiece p) => Quaternion.Inverse(root.rotation) * p.transform.rotation;

    // Anchors are the connectors; this is the point the normalised frame is built around.
    static bool TryCentre(List<BuildingPiece> pieces, Transform root, out Vector3 centre)
    {
        centre = Vector3.zero;
        var anchors = pieces.Where(Connector).ToList();
        if (anchors.Count == 0) return false;
        foreach (var p in anchors) centre += Local(root, p);
        centre /= anchors.Count;
        return true;
    }

    // Median tube-to-nearest-connector distance: the build's own notion of one grid step.
    static bool TryUnit(List<BuildingPiece> pieces, Transform root, out float unit)
    {
        unit = 1f;
        var ts = pieces.Where(Tube).ToList();
        var cs = pieces.Where(Connector).ToList();
        if (ts.Count == 0 || cs.Count == 0) return false;
        var distances = new List<float>();
        foreach (var t in ts)
        {
            float best = float.PositiveInfinity;
            foreach (var c in cs)
                best = Mathf.Min(best, Vector3.Distance(Local(root, t), Local(root, c)));
            if (best > 0.000001f && !float.IsInfinity(best)) distances.Add(best);
        }
        if (distances.Count == 0) return false;
        distances.Sort();
        int m = distances.Count / 2;
        float median = distances.Count % 2 == 1 ? distances[m] : (distances[m - 1] + distances[m]) * 0.5f;
        if (median <= 0.000001f) return false;
        unit = median;
        return true;
    }

    // Kuhn's augmenting-path search. visitedRows is what keeps this terminating: without it a
    // dense tolerance band can re-enter the same row through different columns and recurse forever.
    static bool Augment(int i, float[,] d, float bound, bool[] visitedCols, bool[] visitedRows, int[] owner)
    {
        if (visitedRows[i]) return false;
        visitedRows[i] = true;
        for (int j = 0; j < owner.Length; j++)
        {
            if (visitedCols[j] || d[i, j] > bound + 1e-5f) continue;
            visitedCols[j] = true;
            if (owner[j] < 0 || Augment(owner[j], d, bound, visitedCols, visitedRows, owner))
            {
                owner[j] = i;
                return true;
            }
        }
        return false;
    }

    static bool Feasible(float[,] d, float bound)
    {
        int n = d.GetLength(0), m = d.GetLength(1);
        int[] owner = Enumerable.Repeat(-1, m).ToArray();
        int count = 0;
        for (int i = 0; i < n; i++)
            if (Augment(i, d, bound, new bool[m], new bool[n], owner)) count++;
        return count == Mathf.Min(n, m);
    }

    // Square-assignment Hungarian (Jonker-Volgenant style potentials). Requires a square matrix.
    static int[] Hungarian(double[,] a)
    {
        int n = a.GetLength(0);
        if (n == 0) return new int[0];
        if (a.GetLength(1) != n) throw new ArgumentException("Hungarian requires a square matrix.");
        var u = new double[n + 1]; var v = new double[n + 1];
        var p = new int[n + 1]; var way = new int[n + 1];
        for (int i = 1; i <= n; i++)
        {
            p[0] = i;
            int j0 = 0;
            var minv = Enumerable.Repeat(double.PositiveInfinity, n + 1).ToArray();
            var used = new bool[n + 1];
            do
            {
                used[j0] = true;
                int i0 = p[j0], j1 = 0;
                double delta = double.PositiveInfinity;
                for (int j = 1; j <= n; j++) if (!used[j])
                {
                    double cur = a[i0 - 1, j - 1] - u[i0] - v[j];
                    if (cur < minv[j]) { minv[j] = cur; way[j] = j0; }
                    if (minv[j] < delta) { delta = minv[j]; j1 = j; }
                }
                for (int j = 0; j <= n; j++)
                    if (used[j]) { u[p[j]] += delta; v[j] -= delta; }
                    else minv[j] -= delta;
                j0 = j1;
            } while (p[j0] != 0);
            do { int j1 = way[j0]; p[j0] = p[j1]; j0 = j1; } while (j0 != 0);
        }
        var answer = Enumerable.Repeat(-1, n).ToArray();
        for (int j = 1; j <= n; j++) if (p[j] > 0) answer[p[j] - 1] = j - 1;
        return answer;
    }

    static List<Tuple<int, int>> Assign(List<BuildingPiece> ps, List<BuildingPiece> ts,
        Transform pRoot, Transform tRoot, Vector3 pc, Vector3 tc, float pu, float tu, Quaternion align)
    {
        int n = ps.Count, m = ts.Count;
        var result = new List<Tuple<int, int>>();
        if (n == 0 || m == 0) return result;
        // d stays in "participant rows x target columns" order; the padding matrix below is not.
        float[,] d = new float[n, m];
        var candidates = new List<float>();
        for (int i = 0; i < n; i++) for (int j = 0; j < m; j++)
        {
            Vector3 p = align * ((Local(pRoot, ps[i]) - pc) / pu);
            Vector3 t = (Local(tRoot, ts[j]) - tc) / tu;
            d[i, j] = Vector3.Distance(p, t);
            candidates.Add(d[i, j]);
        }
        candidates.Sort();
        int lo = 0, hi = candidates.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (Feasible(d, candidates[mid])) hi = mid;
            else lo = mid + 1;
        }
        float bottleneck = candidates[lo];

        // Pad to square, minimising total distance among the pairs inside the bottleneck.
        int size = Mathf.Max(n, m);
        var costs = new double[size, size];
        for (int i = 0; i < size; i++) for (int j = 0; j < size; j++)
            costs[i, j] = (i < n && j < m && d[i, j] <= bottleneck + 1e-5f)
                ? d[i, j] + 1e-9 * (i * (double)size + j)   // stable tie-break
                : 1e7;
        var map = Hungarian(costs);
        for (int i = 0; i < n; i++)
            if (map[i] >= 0 && map[i] < m && d[i, map[i]] <= bottleneck + 1e-4f)
                result.Add(Tuple.Create(i, map[i]));
        return result;
    }

    // Thin wrapper kept for the alignment seed search: identity similarity over the
    // raw q. All the assignment weight now lives in AllAssignmentsBetween.
    static List<Tuple<int, int>> AllAssignments(List<BuildingPiece> ps, List<BuildingPiece> ts,
        Transform pr, Transform tr, Vector3 pc, Vector3 tc, float pu, float tu, Quaternion q)
    {
        return AllAssignmentsBetween(ps, ts, pr, tr, pc, tc, pu, tu, q,
            out _, out _);
    }

    // Assignment solver over normalised points, optionally scored through a fitted similarity.
    // When 'fit' is supplied every participant point is pushed through it before the distance
    // is taken, which is what lets co-alignment absorb a rigid offset instead of penalising it.
    static List<Tuple<int, int>> AllAssignmentsBetween(List<BuildingPiece> ps, List<BuildingPiece> ts,
        Transform pr, Transform tr, Vector3 pc, Vector3 tc, float pu, float tu, Quaternion q,
        out List<Vector3> participantPoints, out List<Vector3> targetPoints)
    {
        return AllAssignmentsBetween(ps, ts, pr, tr, pc, tc, pu, tu, q,
            out participantPoints, out targetPoints,
            new Similarity { rotation = q, scale = 1f, translation = Vector3.zero }, false);
    }

    static List<Tuple<int, int>> AllAssignmentsBetween(List<BuildingPiece> ps, List<BuildingPiece> ts,
        Transform pr, Transform tr, Vector3 pc, Vector3 tc, float pu, float tu, Quaternion q,
        out List<Vector3> participantPoints, out List<Vector3> targetPoints,
        Similarity fit, bool applyFit)
    {
        participantPoints = ps.Select(p => (Local(pr, p) - pc) / pu).ToList();
        targetPoints = ts.Select(t => (Local(tr, t) - tc) / tu).ToList();

        var result = new List<Tuple<int, int>>();
        foreach (bool tube in new[] { true, false })
        {
            var aIdx = Enumerable.Range(0, ps.Count).Where(i => Tube(ps[i]) == tube).ToList();
            var bIdx = Enumerable.Range(0, ts.Count).Where(i => Tube(ts[i]) == tube).ToList();
            if (aIdx.Count == 0 || bIdx.Count == 0) continue;

            int n = aIdx.Count, m = bIdx.Count;
            var d = new float[n, m];
            var candidates = new List<float>();
            for (int i = 0; i < n; i++) for (int j = 0; j < m; j++)
            {
                Vector3 pv = applyFit ? Apply(fit, participantPoints[aIdx[i]]) : q * participantPoints[aIdx[i]];
                d[i, j] = Vector3.Distance(pv, targetPoints[bIdx[j]]);
                candidates.Add(d[i, j]);
            }

            candidates.Sort();
            int lo = 0, hi = candidates.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (Feasible(d, candidates[mid])) hi = mid;
                else lo = mid + 1;
            }
            float bottleneck = candidates[lo];

            int size = Mathf.Max(n, m);
            var costs = new double[size, size];
            for (int i = 0; i < size; i++) for (int j = 0; j < size; j++)
                costs[i, j] = (i < n && j < m && d[i, j] <= bottleneck + 1e-5f)
                    ? d[i, j] + 1e-9 * (i * (double)size + j)
                    : 1e7;

            var map = Hungarian(costs);
            for (int i = 0; i < n; i++)
                if (map[i] >= 0 && map[i] < m && d[i, map[i]] <= bottleneck + 1e-4f)
                    result.Add(Tuple.Create(aIdx[i], bIdx[map[i]]));
        }
        return result;
    }


    // Horn's quaternion fit: Jacobi diagonalization of a symmetric 4x4 matrix.
    static Quaternion FitRotation(List<Tuple<Vector3, Vector3>> pairs)
    {
        if (pairs.Count < 3) return Quaternion.identity;
        Vector3 pa = Vector3.zero, pb = Vector3.zero;
        foreach (var pair in pairs) { pa += pair.Item1; pb += pair.Item2; }
        pa /= pairs.Count; pb /= pairs.Count;
        float sxx = 0, sxy = 0, sxz = 0, syx = 0, syy = 0, syz = 0, szx = 0, szy = 0, szz = 0;
        foreach (var pair in pairs)
        {
            Vector3 a = pair.Item1 - pa, b = pair.Item2 - pb;
            sxx += a.x * b.x; sxy += a.x * b.y; sxz += a.x * b.z;
            syx += a.y * b.x; syy += a.y * b.y; syz += a.y * b.z;
            szx += a.z * b.x; szy += a.z * b.y; szz += a.z * b.z;
        }
        float[,] matrix = {
            {sxx+syy+szz, syz-szy,     szx-sxz,     sxy-syx},
            {syz-szy,     sxx-syy-szz, sxy+syx,     szx+sxz},
            {szx-sxz,     sxy+syx,     -sxx+syy-szz, syz+szy},
            {sxy-syx,     szx+sxz,     syz+szy,     -sxx-syy+szz}
        };
        float[,] vectors = new float[4, 4];
        for (int i = 0; i < 4; i++) vectors[i, i] = 1f;
        for (int iteration = 0; iteration < 64; iteration++)
        {
            int p = 0, q = 1;
            float largest = 0f;
            for (int i = 0; i < 4; i++) for (int j = i + 1; j < 4; j++)
                if (Mathf.Abs(matrix[i, j]) > largest)
                {
                    largest = Mathf.Abs(matrix[i, j]); p = i; q = j;
                }
            if (largest < 1e-7f) break;
            float pp = matrix[p, p], qq = matrix[q, q], pq = matrix[p, q];
            float angle = 0.5f * Mathf.Atan2(2f * pq, qq - pp);
            float c = Mathf.Cos(angle), s = Mathf.Sin(angle);
            for (int k = 0; k < 4; k++) if (k != p && k != q)
            {
                float kp = matrix[k, p], kq = matrix[k, q];
                matrix[k, p] = matrix[p, k] = c * kp - s * kq;
                matrix[k, q] = matrix[q, k] = s * kp + c * kq;
            }
            matrix[p, p] = c * c * pp - 2f * c * s * pq + s * s * qq;
            matrix[q, q] = s * s * pp + 2f * c * s * pq + c * c * qq;
            matrix[p, q] = matrix[q, p] = 0f;
            for (int k = 0; k < 4; k++)
            {
                float vp = vectors[k, p], vq = vectors[k, q];
                vectors[k, p] = c * vp - s * vq;
                vectors[k, q] = s * vp + c * vq;
            }
        }
        int best = 0;
        for (int i = 1; i < 4; i++) if (matrix[i, i] > matrix[best, best]) best = i;
        return Quaternion.Normalize(new Quaternion(vectors[1, best], vectors[2, best],
            vectors[3, best], vectors[0, best]));
    }

    // Full similarity fit from correspondences: rotation + uniform scale + translation.
    // Horn's method gives the rotation; the scale is the ratio of the pair spreads, which
    // is exact for a similarity and needs no extra unknowns in the eigenproblem.
    struct Similarity
    {
        public Quaternion rotation;
        public float scale;
        public Vector3 translation;
    }

    static Similarity FitSimilarity(List<Tuple<Vector3, Vector3>> pairs, bool solveRotation, float scaleClamp)
    {
        var fit = new Similarity { rotation = Quaternion.identity, scale = 1f, translation = Vector3.zero };
        if (pairs == null || pairs.Count == 0) return fit;

        Vector3 a0 = Vector3.zero, b0 = Vector3.zero;
        foreach (var pair in pairs) { a0 += pair.Item1; b0 += pair.Item2; }
        a0 /= pairs.Count; b0 /= pairs.Count;

        Quaternion q = solveRotation && pairs.Count >= 3 ? FitRotation(pairs) : Quaternion.identity;
        if (q.w < 0f) q = new Quaternion(-q.x, -q.y, -q.z, -q.w);   // canonical hemisphere

        // Least-squares uniform scale for the chosen rotation: <rotated a, b> / <a, a>.
        float num = 0f, den = 0f;
        foreach (var pair in pairs)
        {
            Vector3 a = pair.Item1 - a0;
            Vector3 b = pair.Item2 - b0;
            num += Vector3.Dot(q * a, b);
            den += a.sqrMagnitude;
        }
        float scale = den > 1e-12f ? num / den : 1f;
        if (float.IsNaN(scale) || float.IsInfinity(scale)) scale = 1f;
        scale = Mathf.Clamp(scale, 1f - scaleClamp, 1f + scaleClamp);
        if (scale <= 1e-6f) scale = 1f;

        fit.rotation = q;
        fit.scale = scale;
        // Translation is whatever puts the rotated+scaled participant centroid on the target's.
        fit.translation = b0 - (q * a0) * scale;
        return fit;
    }

    // Apply a similarity to a normalised participant point.
    static Vector3 Apply(Similarity fit, Vector3 v) => (fit.rotation * v) * fit.scale + fit.translation;

    // Co-alignment: fit the similarity from the current correspondences, apply it, re-solve
    // the assignment, repeat. Returns the final transform and the mapping it was scored under.
    static void CoAlign(List<BuildingPiece> ps, List<BuildingPiece> ts, Transform pRoot, Transform tRoot,
        Vector3 pc, Vector3 tc, float pu, float tu, Quaternion seed,
        Settings settings, out Similarity fit, out List<Tuple<int, int>> mappings, out int iterations)
    {
        fit = new Similarity { rotation = seed, scale = 1f, translation = Vector3.zero };

        // Work in normalised participant units, mapping onto normalised target units, so the
        // fitted scale measures a genuine structural size difference rather than the raw prefab
        // scale. Points are fed in as (participant - pc)/pu and (target - tc)/tu.
        mappings = AllAssignmentsBetween(ps, ts, pRoot, tRoot, pc, tc, pu, tu, seed, out var participantPoints, out var targetPoints);
        iterations = 0;

        for (int pass = 0; pass < settings.CoAlignIterations; pass++)
        {
            iterations = pass + 1;
            if (mappings.Count < 2) break;

            var pairs = new List<Tuple<Vector3, Vector3>>();
            foreach (var ij in mappings)
                pairs.Add(Tuple.Create(participantPoints[ij.Item1], targetPoints[ij.Item2]));

            var candidate = FitSimilarity(pairs, settings.coAlignSolveRotation, settings.ScaleClamp);

            var next = AllAssignmentsBetween(ps, ts, pRoot, tRoot, pc, tc, pu, tu,
                candidate.rotation, out participantPoints, out targetPoints,
                candidate, true);

            bool converged = next.Count == mappings.Count;
            fit = candidate;
            mappings = next;
            if (converged && pass > 0) break;
        }
    }


    // Smallest angle over the symmetries of both pieces. INFINITE when the types differ, so the
    // caller reports it as "not comparable" rather than as a 50-degree error.
    public const float IncomparableAngle = 180f + 1f;
    static float ErrorAngle(BuildingPiece t, BuildingPiece p, Quaternion tr, Quaternion pr)
    {
        if (t.pieceType != p.pieceType) return IncomparableAngle;
        var ta = new List<Quaternion> { tr };
        var pb = new List<Quaternion> { pr };
        // Offsets are assumed to be in piece-local (canonical) coordinates.
        if (t.symmetries != null)
            foreach (var s in t.symmetries) if (s != null) ta.Add(tr * s.rotationalOffsetFromCanonical);
        if (p.symmetries != null)
            foreach (var s in p.symmetries) if (s != null) pb.Add(pr * s.rotationalOffsetFromCanonical);
        float best = 180f;
        foreach (var a in ta) foreach (var b in pb) best = Mathf.Min(best, Quaternion.Angle(a, b));
        return best;
    }

    // Snap a unit direction to a canonical sign, resolving negative zero and axis ties
    // deterministically so the same physical axis always yields the same vector.
    static Vector3 Canonical(Vector3 v)
    {
        const float eps = 1e-4f;
        float ax = Mathf.Abs(v.x), ay = Mathf.Abs(v.y), az = Mathf.Abs(v.z);
        if (ax <= eps && ay <= eps && az <= eps) return Vector3.zero;
        if (ax > eps) return v.x < 0f ? -v : v;
        if (ay > eps) return v.y < 0f ? -v : v;
        return v.z < 0f ? -v : v;
    }

    static List<Vector3> Axes(List<BuildingPiece> pieces, Transform root, Vector3 centre, float unit, Quaternion q)
    {
        var axes = new List<Vector3>();
        foreach (var piece in pieces)
        {
            Vector3 v = q * ((Local(root, piece) - centre) / unit);
            if (v.sqrMagnitude < 1e-8f) continue;
            v = Canonical(v.normalized);
            if (v == Vector3.zero) continue;
            if (!axes.Any(a => Vector3.Dot(a, v) > 0.999999f)) axes.Add(v);
        }
        return axes;
    }

    static float AxisError(List<Vector3> a, List<Vector3> b)
    {
        if (a.Count == 0 || b.Count == 0 || a.Count != b.Count) return 180f;
        int n = a.Count;
        var d = new float[n, n];
        var values = new List<float>();
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++)
        {
            d[i, j] = Mathf.Acos(Mathf.Clamp(Mathf.Abs(Vector3.Dot(a[i], b[j])), -1, 1)) * Mathf.Rad2Deg;
            values.Add(d[i, j]);
        }
        values.Sort();
        int lo = 0, hi = values.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (Feasible(d, values[mid])) hi = mid;
            else lo = mid + 1;
        }
        return values[lo];
    }

    // Count actual tube-end / connector-socket pairs, not just serialized links.
    // A saved build can lose an attachedAttachPoint reference while its two
    // attachment transforms still coincide in the assembled pose.
    sealed class ConnectionPort
    {
        public BuildingPiece piece;
        public AttachPoint point;
        public Transform pose;
        public ConnectionPort linked;
    }

    static AttachPoint ReadAttachedPoint(AttachPoint point)
    {
        if (point == null) return null;
        // AttachPoint resolves a saved piece and index. An obsolete index or
        // missing list must not prevent checking the remaining physical ports.
        try { return point.attachedAttachPoint; }
        catch (ArgumentOutOfRangeException) { return null; }
        catch (IndexOutOfRangeException) { return null; }
        catch (NullReferenceException) { return null; }
    }

    static List<Tuple<BuildingPiece, BuildingPiece>> TargetConnections(
        List<BuildingPiece> pieces, Transform root, float referenceUnit,
        Settings settings)
    {
        var result = new List<Tuple<BuildingPiece, BuildingPiece>>();
        var ports = new List<ConnectionPort>();
        var byPoint = new Dictionary<AttachPoint, ConnectionPort>();
        var byPose = new Dictionary<Transform, ConnectionPort>();
        foreach (var piece in pieces)
        {
            if (piece.attachPoints != null)
                foreach (var ap in piece.attachPoints)
                {
                    if (ap == null || byPoint.ContainsKey(ap)) continue;
                    ConnectionPort existing;
                    if (ap.attachTransform != null && byPose.TryGetValue(ap.attachTransform, out existing))
                    {
                        if (existing.piece == piece) byPoint[ap] = existing;
                        continue;
                    }
                    var port = new ConnectionPort { piece = piece, point = ap, pose = ap.attachTransform };
                    ports.Add(port);
                    byPoint.Add(ap, port);
                    if (port.pose != null) byPose.Add(port.pose, port);
                }
            // BuildingPiece.GenAttachPoints uses direct children named Attach.
            // Include a physical port omitted from the serialized list, too.
            for (int i = 0; i < piece.transform.childCount; i++)
            {
                Transform child = piece.transform.GetChild(i);
                if (!child.name.Contains("Attach") || byPose.ContainsKey(child)) continue;
                var port = new ConnectionPort { piece = piece, pose = child };
                ports.Add(port);
                byPose.Add(child, port);
            }
        }

        foreach (var port in ports)
        {
            var other = ReadAttachedPoint(port.point);
            if (other == null) continue;
            ConnectionPort partner;
            if (!byPoint.TryGetValue(other, out partner) &&
                (other.attachTransform == null || !byPose.TryGetValue(other.attachTransform, out partner)))
                continue; // external or unavailable port; never cross build roots
            if (port.piece == partner.piece || Tube(port.piece) == Tube(partner.piece)) continue;
            port.linked = partner;
        }

        var occupied = new HashSet<ConnectionPort>();
        // Honor reciprocal records first, then one-sided records. A physical
        // socket is used at most once, even if both endpoints record the link.
        foreach (var port in ports.OrderByDescending(p => p.linked != null && p.linked.linked == p))
        {
            var partner = port.linked;
            if (partner == null || occupied.Contains(port) || occupied.Contains(partner)) continue;
            occupied.Add(port);
            occupied.Add(partner);
            result.Add(Tube(port.piece) ? Tuple.Create(port.piece, partner.piece) :
                Tuple.Create(partner.piece, port.piece));
        }

        // Recover missing records using the physical attachment transforms.
        // BuildingPiece.GetPotentialAlignment mates ports at the same position
        // with opposing forward axes. Axial twist is not an attachment test.
        // Use a tight fraction of a reference grid step, NOT piece-center overlap.
        var tubes = ports.Where(p => Tube(p.piece) && p.pose != null && !occupied.Contains(p)).ToList();
        var connectors = ports.Where(p => Connector(p.piece) && p.pose != null && !occupied.Contains(p)).ToList();
        int n = tubes.Count, m = connectors.Count;
        if (n == 0 || m == 0 || referenceUnit <= 0f) return result;
        float tolerance = referenceUnit * Mathf.Clamp(settings.connectionPortTolerance, 0f, 0.1f);
        float facingThreshold = -Mathf.Cos(Mathf.Clamp(settings.connectionPortAngleTolerance, 0f, 45f) * Mathf.Deg2Rad);
        int size = n + m;
        const double unmatchedCost = 10.0, invalidCost = 1000000.0;
        var costs = new double[size, size];
        for (int i = 0; i < size; i++)
            for (int j = 0; j < size; j++)
                costs[i, j] = i >= n && j >= m ? 0.0 :
                    i >= n || j >= m ? unmatchedCost : invalidCost;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < m; j++)
            {
                Transform a = tubes[i].pose, b = connectors[j].pose;
                float distance = Vector3.Distance(root.InverseTransformPoint(a.position),
                    root.InverseTransformPoint(b.position));
                if (distance > tolerance + 1e-6f || Vector3.Dot(a.forward, b.forward) > facingThreshold + 1e-6f)
                    continue;
                costs[i, j] = distance / Mathf.Max(referenceUnit, 1e-6f);
            }
        // Maximize the number of valid port pairs, then minimize their gap.
        // This avoids a greedy nearest-port match stealing another valid socket.
        int[] mapping = Hungarian(costs);
        for (int i = 0; i < n; i++)
        {
            int j = mapping[i];
            if (j >= 0 && j < m && costs[i, j] < unmatchedCost)
                result.Add(Tuple.Create(tubes[i].piece, connectors[j].piece));
        }
        return result;
    }

    // Deterministic seed list. Identity is produced by forward/up, so it is not listed twice.
    static IEnumerable<Quaternion> AlignmentSeeds()
    {
        Vector3[] directions = { Vector3.right, Vector3.left, Vector3.up, Vector3.down,
            Vector3.forward, Vector3.back };
        foreach (var forward in directions)
            foreach (var up in directions)
            {
                if (Mathf.Abs(Vector3.Dot(forward, up)) > 0.5f) continue;
                Quaternion seed = Quaternion.LookRotation(forward, up);
                yield return seed;
            }
    }

    // Candidate correspondence maximizes the number of same-category pieces inside tolerance.
    // A forced connector-anchor correspondence ensures the candidate really uses its named anchors.
    // Dummy rows/columns allow unmatched pieces instead of forcing distant, bogus matches.
    static List<Tuple<int, int>> AnchorAssignment(List<BuildingPiece> ps, List<BuildingPiece> ts,
        Vector3[] pPoints, Vector3[] tPoints, Quaternion rotation, Vector3 translation,
        int pAnchor, int tAnchor, float tolerance, out float sumError)
    {
        int n = ps.Count, m = ts.Count, size = n + m;
        const double unmatchedCost = 10.0;
        const double invalidCost = 1000000.0;
        var costs = new double[size, size];
        for (int i = 0; i < size; i++)
            for (int j = 0; j < size; j++)
                costs[i, j] = (i >= n && j >= m) ? 0.0 :
                    ((i >= n || j >= m) ? unmatchedCost : invalidCost);

        for (int i = 0; i < n; i++) for (int j = 0; j < m; j++)
        {
            if (Tube(ps[i]) != Tube(ts[j])) continue;
            // Force each anchor to correspond to its nominated counterpart.
            if ((i == pAnchor) != (j == tAnchor)) continue;
            float d = Vector3.Distance(rotation * pPoints[i] + translation, tPoints[j]);
            if (d <= tolerance + 1e-5f)
                costs[i, j] = d + 1e-8 * (i * (double)size + j);
        }
        // The selected anchors must be matched, even if a user changes the tolerance to 0.
        costs[pAnchor, tAnchor] = 0.0;
        var assignment = Hungarian(costs);
        var matches = new List<Tuple<int, int>>();
        sumError = 0f;
        for (int i = 0; i < n; i++)
        {
            int j = assignment[i];
            if (j < 0 || j >= m || costs[i, j] >= unmatchedCost) continue;
            matches.Add(Tuple.Create(i, j));
            sumError += Vector3.Distance(rotation * pPoints[i] + translation, tPoints[j]);
        }
        return matches;
    }

    // Evaluate every target connector against every participant connector. For each
    // anchor pair, search all 24 proper orthogonal orientation frames. This is a
    // conservative superset of elbow/tee connector symmetries, not a claim that
    // every connector has 24 physically equivalent port arrangements.
    static void FindBestAnchoredAlignment(List<BuildingPiece> ps, List<BuildingPiece> ts,
        Transform participantRoot, Transform targetRoot, Vector3 pc, Vector3 tc,
        float pu, float tu, Settings settings,
        out Quaternion bestRotation, out Vector3 bestTranslation,
        out List<Tuple<int, int>> bestMatches, out int bestPAnchor, out int bestTAnchor,
        out int bestOrientation, out int candidatesEvaluated, out float bestError,
        List<AlignmentCandidate> trace)
    {
        var pPoints = ps.Select(p => (Local(participantRoot, p) - pc) / pu).ToArray();
        var tPoints = ts.Select(t => (Local(targetRoot, t) - tc) / tu).ToArray();
        var orientations = AlignmentSeeds().ToArray();
        bestRotation = Quaternion.identity;
        bestTranslation = Vector3.zero;
        bestMatches = new List<Tuple<int, int>>();
        bestPAnchor = -1; bestTAnchor = -1; bestOrientation = -1;
        candidatesEvaluated = 0;
        bestError = float.PositiveInfinity;
        for (int ti = 0; ti < ts.Count; ti++)
        {
            if (!Connector(ts[ti])) continue;
            for (int pi = 0; pi < ps.Count; pi++)
            {
                if (!Connector(ps[pi])) continue;
                // Express the 24 candidate frames relative to the two actual anchors.
                Quaternion tr = Rotation(targetRoot, ts[ti]);
                Quaternion pr = Rotation(participantRoot, ps[pi]);
                for (int oi = 0; oi < orientations.Length; oi++)
                {
                    Quaternion q = tr * orientations[oi] * Quaternion.Inverse(pr);
                    Vector3 shift = tPoints[ti] - q * pPoints[pi];
                    float error;
                    var mapping = AnchorAssignment(ps, ts, pPoints, tPoints, q, shift,
                        pi, ti, settings.PositionTolerance, out error);
                    candidatesEvaluated++;
                    bool improved = mapping.Count > bestMatches.Count ||
                        (mapping.Count == bestMatches.Count && error < bestError - 1e-5f);
                    if (trace != null)
                        trace.Add(new AlignmentCandidate {
                            search = AlignmentSearch.GeometricProperty,
                            candidateNumber = candidatesEvaluated, orientationIndex = oi,
                            matchedCount = mapping.Count, targetCount = ts.Count, residual = error,
                            improved = improved, rotation = q, scale = tu / pu,
                            translation = tc + tu * shift - (q * pc) * (tu / pu),
                            targetPivotLocal = Local(targetRoot, ts[ti]),
                            participantPivotLocal = Local(participantRoot, ps[pi]),
                            targetPivotPath = AnchorHierarchyPath(targetRoot, ts[ti].transform),
                            participantPivotPath = AnchorHierarchyPath(participantRoot, ps[pi].transform),
                            matchedParticipantLocal = mapping.Select(pair => Local(participantRoot, ps[pair.Item1])).ToArray()
                        });
                    if (improved)
                    {
                        bestRotation = q; bestTranslation = shift;
                        bestMatches = mapping; bestError = error;
                        bestPAnchor = pi; bestTAnchor = ti; bestOrientation = oi;
                    }
                }
            }
        }
    }

    // -------------------------------------------------------------------------
    // CONNECTED STRUCTURAL ALIGNMENT (shared by all official scores)
    // -------------------------------------------------------------------------
    // For each same-type connector anchor pair and each rotation explicitly
    // declared on the two connectors, rotate the participant relative to the
    // target, then find the largest CONNECTED, one-to-one tube/connector match.
    // A node gets structural credit only when its attachment to an already
    // matched neighboring node exists in the participant build. Invalid branches
    // stop there; other branches continue. Colors are intentionally ignored.
    // Property scores break equal structural-count ties but never add structural credit.

    sealed class StructureGraph
    {
        public bool[,] linked;
        public List<int>[] neighbors;
        public int attachmentCount;
    }

    static StructureGraph MakeStructureGraph(List<BuildingPiece> pieces,
        List<Tuple<BuildingPiece, BuildingPiece>> connections)
    {
        int n = pieces.Count;
        var graph = new StructureGraph {
            linked = new bool[n, n],
            neighbors = new List<int>[n],
            attachmentCount = 0
        };
        for (int i = 0; i < n; i++) graph.neighbors[i] = new List<int>();
        var indexes = new Dictionary<BuildingPiece, int>();
        for (int i = 0; i < n; i++) indexes[pieces[i]] = i;
        foreach (var connection in connections)
        {
            int a, b;
            if (!indexes.TryGetValue(connection.Item1, out a) ||
                !indexes.TryGetValue(connection.Item2, out b) || a == b) continue;
            if (graph.linked[a, b]) continue;
            graph.linked[a, b] = graph.linked[b, a] = true;
            graph.neighbors[a].Add(b);
            graph.neighbors[b].Add(a);
            graph.attachmentCount++;
        }
        return graph;
    }

    static List<Quaternion> ConnectorRotationOptions(BuildingPiece piece)
    {
        var rotations = new List<Quaternion> { Quaternion.identity };
        if (piece.symmetries != null)
            foreach (var symmetry in piece.symmetries)
            {
                if (symmetry == null) continue;
                var option = symmetry.rotationalOffsetFromCanonical;
                if (!rotations.Any(q => Quaternion.Angle(q, option) < 0.01f))
                    rotations.Add(option);
            }
        return rotations;
    }

    sealed class BranchMatchSearch
    {
        const int SearchBudget = 50000;
        public readonly int[] order;
        public readonly int[] parent;
        public readonly int[] assignment;
        public readonly bool[] participantTaken;
        public readonly bool[,] eligible;
        public readonly float[,] distances;
        public readonly StructureGraph targetGraph, participantGraph;
        public int[] bestAssignment;
        public int bestCount;
        public float bestError;
        public int searchSteps;
        public bool truncated;

        public BranchMatchSearch(int targetCount, int participantCount, int tAnchor,
            int pAnchor, bool[,] canMatch, float[,] positionDistances,
            StructureGraph targetLinks, StructureGraph participantLinks)
        {
            eligible = canMatch;
            distances = positionDistances;
            targetGraph = targetLinks;
            participantGraph = participantLinks;
            assignment = Enumerable.Repeat(-1, targetCount).ToArray();
            participantTaken = new bool[participantCount];
            parent = Enumerable.Repeat(-1, targetCount).ToArray();
            var traversal = new List<int>();
            var visited = new bool[targetCount];
            var queue = new Queue<int>();
            visited[tAnchor] = true;
            queue.Enqueue(tAnchor);
            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                traversal.Add(current);
                foreach (int next in targetLinks.neighbors[current])
                {
                    if (visited[next]) continue;
                    visited[next] = true;
                    parent[next] = current;
                    queue.Enqueue(next);
                }
            }
            order = traversal.ToArray();
            assignment[tAnchor] = pAnchor;
            participantTaken[pAnchor] = true;
            bestAssignment = (int[])assignment.Clone();
            bestCount = 1;
            bestError = distances[tAnchor, pAnchor];
        }

        public void Run()
        {
            Recurse(1, 1, bestError);
        }

        void Recurse(int depth, int count, float error)
        {
            if (++searchSteps > SearchBudget)
            {
                truncated = true;
                return;
            }
            if (count + order.Length - depth < bestCount) return;
            if (depth == order.Length)
            {
                if (count > bestCount ||
                    (count == bestCount && error < bestError - 1e-5f))
                {
                    bestCount = count;
                    bestError = error;
                    bestAssignment = (int[])assignment.Clone();
                }
                return;
            }
            int t = order[depth];
            int tParent = parent[t];
            int pParent = tParent >= 0 ? assignment[tParent] : -1;

            if (pParent >= 0)
            {
                foreach (int p in participantGraph.neighbors[pParent])
                {
                    if (participantTaken[p] || !eligible[t, p]) continue;
                    bool linksAgree = true;
                    // A matched target edge must map to a real participant edge,
                    // including graph cycles and paths beyond the BFS parent edge.
                    for (int previous = 0; previous < depth; previous++)
                    {
                        int tOther = order[previous];
                        int pOther = assignment[tOther];
                        if (pOther >= 0 && targetGraph.linked[t, tOther] &&
                            !participantGraph.linked[p, pOther])
                        {
                            linksAgree = false;
                            break;
                        }
                    }
                    if (!linksAgree) continue;
                    assignment[t] = p;
                    participantTaken[p] = true;
                    Recurse(depth + 1, count + 1, error + distances[t, p]);
                    participantTaken[p] = false;
                    assignment[t] = -1;
                    if (truncated) return;
                }
            }
            // Skipping a node prevents its descendants from receiving structural
            // credit via this branch; other pivot-connected branches are examined.
            Recurse(depth + 1, count, error);
        }
    }

    // Preserve every structurally accepted pair. Complete the correspondence only
    // in the SAME candidate frame, including pieces beyond a broken branch.
    // Remaining pieces are matched one-to-one by category and distance; no new
    // rotation, translation, scaling or independent alignment is fitted here.
    static List<Tuple<int, int>> SharedPropertyAssignment(List<BuildingPiece> ps,
        List<BuildingPiece> ts, float[,] distances, int[] structuralMap, float tolerance)
    {
        var mapping = new List<Tuple<int, int>>(); // participant index, target index
        var used = new HashSet<int>();
        for (int t = 0; t < ts.Count; t++)
        {
            int p = structuralMap[t];
            if (p < 0) continue;
            mapping.Add(Tuple.Create(p, t));
            used.Add(p);
        }
        var remainingP = Enumerable.Range(0, ps.Count).Where(p => !used.Contains(p)).ToArray();
        var remainingT = Enumerable.Range(0, ts.Count).Where(t => structuralMap[t] < 0).ToArray();
        int n = remainingP.Length, m = remainingT.Length, size = n + m;
        if (n == 0 || m == 0) return mapping;
        // Valid costs are <= 1. A dummy cost above the maximum total valid cost
        // makes cardinality the primary objective, then minimizes distance.
        double unmatched = size + 1.0, invalid = unmatched * (size + 1.0) * 4.0;
        double divisor = Math.Max(1.0, tolerance + 1e-5);
        var costs = new double[size, size];
        for (int i = 0; i < size; i++)
            for (int j = 0; j < size; j++)
                costs[i, j] = i >= n && j >= m ? 0.0 :
                    i >= n || j >= m ? unmatched : invalid;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < m; j++)
            {
                int p = remainingP[i], t = remainingT[j];
                if (Tube(ps[p]) != Tube(ts[t])) continue;
                if (distances[t, p] <= tolerance + 1e-5f)
                    costs[i, j] = distances[t, p] / divisor;
            }
        var selected = Hungarian(costs);
        for (int i = 0; i < n; i++)
        {
            int j = selected[i];
            if (j >= 0 && j < m && costs[i, j] < unmatched)
                mapping.Add(Tuple.Create(remainingP[i], remainingT[j]));
        }
        return mapping.OrderBy(pair => pair.Item2).ToList();
    }

    static bool ColorPass(BuildingPiece t, BuildingPiece p) =>
        Tube(t) && Tube(p) && t.pieceColor == p.pieceColor;
    static bool ConnectorPass(BuildingPiece t, BuildingPiece p) =>
        Connector(t) && Connector(p) && t.pieceType == p.pieceType;

    // The identical connection routine is used for candidate tie-breaking and
    // the final reported score. Multiple distinct ports between a pair count
    // separately, but no participant attachment can be credited twice.
    static int ScoreConnections(Dictionary<BuildingPiece, BuildingPiece> mapped,
        List<Tuple<BuildingPiece, BuildingPiece>> targetEdges,
        List<Tuple<BuildingPiece, BuildingPiece>> participantEdges,
        List<string> log = null)
    {
        var remaining = new Dictionary<Tuple<BuildingPiece, BuildingPiece>, int>();
        foreach (var edge in participantEdges)
        {
            int count;
            remaining.TryGetValue(edge, out count);
            remaining[edge] = count + 1;
        }
        int correct = 0;
        foreach (var edge in targetEdges)
        {
            BuildingPiece tube, connector;
            string reason;
            if (!mapped.TryGetValue(edge.Item1, out tube)) reason = "missing mapped tube";
            else if (!mapped.TryGetValue(edge.Item2, out connector)) reason = "missing mapped connector";
            else if (!ColorPass(edge.Item1, tube)) reason = "wrong tube color";
            else if (!ConnectorPass(edge.Item2, connector)) reason = "wrong connector type";
            else
            {
                var key = Tuple.Create(tube, connector);
                int available;
                if (remaining.TryGetValue(key, out available) && available > 0)
                {
                    remaining[key] = available - 1;
                    correct++;
                    reason = "PASS";
                }
                else reason = "not connected";
            }
            if (log != null) log.Add($"[CONNECTION] {edge.Item1.name} <-> {edge.Item2.name}: {reason}");
        }
        return correct;
    }

    sealed class PropertyCandidate
    {
        public List<Tuple<int, int>> mapping;
        public int colors, connectors, connections;
        public float residual;
    }

    static PropertyCandidate EvaluateProperties(List<BuildingPiece> ps, List<BuildingPiece> ts,
        float[,] distances, int[] structuralMap, Settings settings,
        List<Tuple<BuildingPiece, BuildingPiece>> targetEdges,
        List<Tuple<BuildingPiece, BuildingPiece>> participantEdges)
    {
        var properties = new PropertyCandidate {
            mapping = SharedPropertyAssignment(ps, ts, distances, structuralMap, settings.PositionTolerance)
        };
        var mapped = new Dictionary<BuildingPiece, BuildingPiece>();
        foreach (var pair in properties.mapping)
        {
            var p = ps[pair.Item1]; var t = ts[pair.Item2];
            mapped.Add(t, p);
            if (ColorPass(t, p)) properties.colors++;
            if (ConnectorPass(t, p)) properties.connectors++;
            properties.residual += distances[pair.Item2, pair.Item1];
        }
        properties.connections = ScoreConnections(mapped, targetEdges, participantEdges);
        return properties;
    }

    // Lexicographic comparison: connected structural count is non-negotiable.
    // Equal structural counts can be disambiguated by the independent properties.
    static bool BetterSharedAlignment(int count, float error, PropertyCandidate properties,
        ConnectedStructuralResult best)
    {
        if (count != best.matchedCount) return count > best.matchedCount;
        if (best.properties == null) return true;
        if (properties.colors != best.properties.colors) return properties.colors > best.properties.colors;
        if (properties.connections != best.properties.connections) return properties.connections > best.properties.connections;
        if (properties.connectors != best.properties.connectors) return properties.connectors > best.properties.connectors;
        if (properties.mapping.Count != best.properties.mapping.Count)
            return properties.mapping.Count > best.properties.mapping.Count;
        if (Mathf.Abs(error - best.residualSum) > 1e-5f) return error < best.residualSum;
        return properties.residual < best.properties.residual - 1e-5f;
    }

    sealed class ConnectedStructuralResult
    {
        public Quaternion rotation = Quaternion.identity;
        public Vector3 translation = Vector3.zero;
        public int targetAnchor = -1, participantAnchor = -1;
        public int targetRotationOption = -1, participantRotationOption = -1;
        public int candidates, truncatedCandidates, winningCandidateNumber;
        public int matchedCount;
        public float residualSum = float.PositiveInfinity;
        public int[] targetToParticipant;
        public float[] positionalErrors;
        public PropertyCandidate properties;
    }

    static ConnectedStructuralResult FindConnectedStructuralAlignment(
        List<BuildingPiece> ps, List<BuildingPiece> ts,
        Transform participantRoot, Transform targetRoot,
        Vector3 pc, Vector3 tc, float targetUnit, Settings settings,
        StructureGraph targetGraph, StructureGraph participantGraph,
        List<Tuple<BuildingPiece, BuildingPiece>> targetEdges,
        List<Tuple<BuildingPiece, BuildingPiece>> participantEdges,
        List<AlignmentCandidate> trace)
    {
        var result = new ConnectedStructuralResult();
        // Deliberately use the TARGET unit for BOTH structures. A participant
        // build with incorrect physical size must not normalize itself into a pass.
        Vector3[] pPoints = ps.Select(p => (Local(participantRoot, p) - pc) / targetUnit).ToArray();
        Vector3[] tPoints = ts.Select(t => (Local(targetRoot, t) - tc) / targetUnit).ToArray();
        Quaternion[] pRotations = ps.Select(p => Rotation(participantRoot, p)).ToArray();
        Quaternion[] tRotations = ts.Select(t => Rotation(targetRoot, t)).ToArray();
        for (int ti = 0; ti < ts.Count; ti++)
        {
            if (!Connector(ts[ti])) continue;
            var tOptions = ConnectorRotationOptions(ts[ti]);
            for (int pi = 0; pi < ps.Count; pi++)
            {
                if (!Connector(ps[pi]) || ps[pi].pieceType != ts[ti].pieceType) continue;
                var pOptions = ConnectorRotationOptions(ps[pi]);
                var testedRotations = new List<Quaternion>();
                for (int to = 0; to < tOptions.Count; to++)
                    for (int po = 0; po < pOptions.Count; po++)
                    {
                        Quaternion q = (tRotations[ti] * tOptions[to]) *
                            Quaternion.Inverse(pRotations[pi] * pOptions[po]);
                        if (testedRotations.Any(previous => Quaternion.Angle(previous, q) < 0.01f))
                            continue;
                        testedRotations.Add(q);
                        Vector3 shift = tPoints[ti] - q * pPoints[pi];
                        result.candidates++;
                        var eligible = new bool[ts.Count, ps.Count];
                        var distances = new float[ts.Count, ps.Count];
                        for (int t = 0; t < ts.Count; t++)
                            for (int p = 0; p < ps.Count; p++)
                            {
                                distances[t, p] = Vector3.Distance(tPoints[t], q * pPoints[p] + shift);
                                bool sameKind = ts[t].pieceType == ps[p].pieceType;
                                bool rotationOK = !Connector(ts[t]) ||
                                    ErrorAngle(ts[t], ps[p], tRotations[t], q * pRotations[p])
                                        <= settings.OrientationTolerance;
                                eligible[t, p] = sameKind && rotationOK &&
                                    distances[t, p] <= settings.PositionTolerance + 1e-5f;
                            }
                        if (!eligible[ti, pi])
                        {
                            if (trace != null)
                                trace.Add(new AlignmentCandidate {
                                    search = AlignmentSearch.ConnectedStructural,
                                    candidateNumber = result.candidates,
                                    targetRotationIndex = to, participantRotationIndex = po,
                                    targetCount = ts.Count, residual = float.PositiveInfinity, rejected = true,
                                    rotation = q, translation = tc + targetUnit * shift - q * pc,
                                    targetPivotLocal = Local(targetRoot, ts[ti]),
                                    participantPivotLocal = Local(participantRoot, ps[pi]),
                                    targetPivotPath = AnchorHierarchyPath(targetRoot, ts[ti].transform),
                                    participantPivotPath = AnchorHierarchyPath(participantRoot, ps[pi].transform),
                                    matchedParticipantLocal = new Vector3[0]
                                });
                            continue;
                        }
                        var search = new BranchMatchSearch(ts.Count, ps.Count, ti, pi,
                            eligible, distances, targetGraph, participantGraph);
                        search.Run();
                        if (search.truncated) result.truncatedCandidates++;
                        var properties = EvaluateProperties(ps, ts, distances, search.bestAssignment,
                            settings, targetEdges, participantEdges);
                        bool improved = BetterSharedAlignment(search.bestCount, search.bestError,
                            properties, result);
                        if (trace != null)
                            trace.Add(new AlignmentCandidate {
                                search = AlignmentSearch.ConnectedStructural,
                                candidateNumber = result.candidates,
                                targetRotationIndex = to, participantRotationIndex = po,
                                matchedCount = search.bestCount, targetCount = ts.Count,
                                residual = search.bestError, improved = improved, truncated = search.truncated,
                                propertyMatches = properties.mapping.Count, correctColors = properties.colors,
                                correctConnectors = properties.connectors, correctConnections = properties.connections,
                                rotation = q, translation = tc + targetUnit * shift - q * pc,
                                targetPivotLocal = Local(targetRoot, ts[ti]),
                                participantPivotLocal = Local(participantRoot, ps[pi]),
                                targetPivotPath = AnchorHierarchyPath(targetRoot, ts[ti].transform),
                                participantPivotPath = AnchorHierarchyPath(participantRoot, ps[pi].transform),
                                matchedParticipantLocal = search.bestAssignment.Where(index => index >= 0)
                                    .Select(index => Local(participantRoot, ps[index])).ToArray()
                            });
                        if (improved)
                        {
                            result.rotation = q;
                            result.translation = shift;
                            result.targetAnchor = ti;
                            result.participantAnchor = pi;
                            result.targetRotationOption = to;
                            result.participantRotationOption = po;
                            result.matchedCount = search.bestCount;
                            result.properties = properties;
                            result.winningCandidateNumber = result.candidates;
                            result.residualSum = search.bestError;
                            result.targetToParticipant = (int[])search.bestAssignment.Clone();
                            result.positionalErrors = new float[ts.Count];
                            for (int t = 0; t < ts.Count; t++)
                            {
                                int p = result.targetToParticipant[t];
                                result.positionalErrors[t] = p >= 0 ? distances[t, p] : float.PositiveInfinity;
                            }
                        }
                    }
            }
        }
        return result;
    }

    static ConnectedStructuralResult ApplyConnectedStructuralGrade(Result r, List<BuildingPiece> ps,
        List<BuildingPiece> ts, Transform participantRoot, Transform targetRoot,
        Vector3 pc, Vector3 tc, float targetUnit, Settings settings,
        List<Tuple<BuildingPiece, BuildingPiece>> targetEdges,
        List<Tuple<BuildingPiece, BuildingPiece>> participantEdges,
        List<AlignmentCandidate> trace)
    {
        var tGraph = MakeStructureGraph(ts, targetEdges);
        var pGraph = MakeStructureGraph(ps, participantEdges);
        var structural = FindConnectedStructuralAlignment(ps, ts, participantRoot,
            targetRoot, pc, tc, targetUnit, settings, tGraph, pGraph, targetEdges, participantEdges, trace);
        r.geometricPositionMatches = structural.properties == null ? 0 : structural.properties.mapping.Count;
        r.structuralCandidatesEvaluated = structural.candidates;
        r.structuralWinningCandidateNumber = structural.winningCandidateNumber;
        r.structuralCandidatesTruncated = structural.truncatedCandidates;
        r.structuralAlignmentRotation = structural.rotation;
        r.structuralAlignmentResidualSum = structural.residualSum;
        r.structuralTargetRotationIndex = structural.targetRotationOption;
        r.structuralParticipantRotationIndex = structural.participantRotationOption;
        r.structurallyMatchedPieces = structural.matchedCount;
        r.correctPositions = structural.matchedCount;
        r.structuralMissing = ts.Count - structural.matchedCount;
        if (structural.targetAnchor >= 0)
        {
            r.structuralTargetAnchorPath = AnchorHierarchyPath(targetRoot,
                ts[structural.targetAnchor].transform);
            r.structuralParticipantAnchorPath = AnchorHierarchyPath(participantRoot,
                ps[structural.participantAnchor].transform);
            r.structuralAlignmentTranslation = tc + targetUnit * structural.translation -
                structural.rotation * pc;
            for (int t = 0; t < ts.Count; t++)
            {
                int p = structural.targetToParticipant[t];
                if (p < 0) continue;
                float rotationError = Connector(ts[t]) ?
                    ErrorAngle(ts[t], ps[p], Rotation(targetRoot, ts[t]),
                        structural.rotation * Rotation(participantRoot, ps[p])) : 0f;
                r.structuralMatches.Add(new StructuralPair {
                    target = ts[t], participant = ps[p],
                    positionError = structural.positionalErrors[t],
                    connectorRotationError = rotationError
                });
            }
        }
        r.diagnosticLog.Add($"[STRUCTURAL GRAPH] {r.correctPositions}/{ts.Count} " +
            $"connected pieces; position-only overlap={r.geometricPositionMatches}/{ts.Count}; " +
            $"target edges={tGraph.attachmentCount}, participant edges={pGraph.attachmentCount}; " +
            $"candidate rotations={r.structuralCandidatesEvaluated}, incomplete searches={r.structuralCandidatesTruncated}");
        r.diagnosticLog.Add($"[STRUCTURAL PIVOT] target={r.structuralTargetAnchorPath} " +
            $"participant={r.structuralParticipantAnchorPath} " +
            $"targetRotationOption={r.structuralTargetRotationIndex} " +
            $"participantRotationOption={r.structuralParticipantRotationIndex}");
        if (tGraph.attachmentCount == 0)
            r.diagnosticLog.Add("[STRUCTURAL WARNING] Target contains no recorded or geometrically recovered tube-connector links; " +
                "branch matching cannot establish structural overlap beyond a pivot.");
        if (r.structuralCandidatesTruncated > 0)
            r.diagnosticLog.Add("[STRUCTURAL WARNING] At least one correspondence search hit the " +
                "50,000-step safety limit; reported maximum may be incomplete.");
        foreach (var match in r.structuralMatches)
            r.diagnosticLog.Add($"[STRUCTURAL PASS] " +
                $"target={AnchorHierarchyPath(targetRoot, match.target.transform)} " +
                $"participant={AnchorHierarchyPath(participantRoot, match.participant.transform)} " +
                $"positionError={match.positionError:F4} " +
                $"connectorRotationError={match.connectorRotationError:F2}");
        var structuralTargets = new HashSet<BuildingPiece>(r.structuralMatches.Select(x => x.target));
        foreach (var target in ts)
        {
            if (structuralTargets.Contains(target)) continue;
            string reason = "no compatible connected branch from the pivot";
            if (structural.targetAnchor >= 0)
            {
                Vector3 targetPoint = (Local(targetRoot, target) - tc) / targetUnit;
                bool anySameType = false, anyInPosition = false, anyValidRotation = false;
                foreach (var candidate in ps)
                {
                    if (candidate.pieceType != target.pieceType) continue;
                    anySameType = true;
                    Vector3 candidatePoint = (Local(participantRoot, candidate) - pc) / targetUnit;
                    float separation = Vector3.Distance(targetPoint,
                        structural.rotation * candidatePoint + structural.translation);
                    if (separation > settings.PositionTolerance + 1e-5f) continue;
                    anyInPosition = true;
                    if (!Connector(target) || ErrorAngle(target, candidate,
                        Rotation(targetRoot, target),
                        structural.rotation * Rotation(participantRoot, candidate)) <= settings.OrientationTolerance)
                        anyValidRotation = true;
                }
                if (!anySameType) reason = "no participant piece with matching type";
                else if (!anyInPosition) reason = "matching type exists, but not at the required structural position";
                else if (!anyValidRotation) reason = "connector rotation does not match";
                else reason = "attachment path broken or candidate needed by another branch";
            }
            r.diagnosticLog.Add($"[STRUCTURAL NO CREDIT] " +
                AnchorHierarchyPath(targetRoot, target.transform) + " reason=" + reason);
        }
        // The axis diagnostic uses the same winning structural rotation.
        var ta = Axes(ts, targetRoot, tc, targetUnit, Quaternion.identity);
        var pa = Axes(ps, participantRoot, pc, targetUnit, structural.rotation);
        r.targetAxisCount = ta.Count;
        r.participantAxisCount = pa.Count;
        r.axisEvaluated = ta.Count > 0 && pa.Count > 0;
        r.structuralAxisError = r.axisEvaluated ? AxisError(ta, pa) : 180f;
        r.structuralAxisCorrect = r.axisEvaluated && r.structuralAxisError <= settings.AxisTolerance;
        return structural;
    }

    // Standalone legacy diagnostic. This method returns only a preview trace;
    // it never calculates, modifies, or supplies an official grading Result.
    public static List<AlignmentCandidate> TraceGeometricDebug(Transform targetRoot,
        Transform participantRoot, Settings settings)
    {
        var trace = new List<AlignmentCandidate>();
        if (targetRoot == null || participantRoot == null) return trace;
        if (settings == null) settings = new Settings();
        var ts = Pieces(targetRoot); var ps = Pieces(participantRoot);
        Vector3 tc, pc; float tu, pu;
        if (!TryCentre(ts, targetRoot, out tc) || !TryCentre(ps, participantRoot, out pc) ||
            !TryUnit(ts, targetRoot, out tu)) return trace;
        if (!TryUnit(ps, participantRoot, out pu)) pu = tu;
        FindBestAnchoredAlignment(ps, ts, participantRoot, targetRoot, pc, tc, pu, tu,
            settings, out _, out _, out _, out _, out _, out _, out _, out _, trace);
        return trace;
    }

    public static Result Grade(Transform targetRoot, Transform participantRoot, Settings settings)
    {
        return Grade(targetRoot, participantRoot, settings, null);
    }

    public static Result Grade(Transform targetRoot, Transform participantRoot, Settings settings,
        List<AlignmentCandidate> trace)
    {
        if (targetRoot == null || participantRoot == null)
        {
            Debug.LogError("FAST: assign both build roots.");
            return null;
        }
        if (settings == null) settings = new Settings();
        var ts = Pieces(targetRoot);
        var ps = Pieces(participantRoot);
        var r = new Result { targetCount = ts.Count, participantCount = ps.Count };
        r.targetTubes = ts.Count(Tube);
        r.targetConnectors = ts.Count(Connector);
        r.missing = ts.Count;
        r.extra = ps.Count;

        Vector3 tc, pc;
        float tu, pu;
        bool tCentre = TryCentre(ts, targetRoot, out tc);
        bool pCentre = TryCentre(ps, participantRoot, out pc);
        bool tUnit = TryUnit(ts, targetRoot, out tu);
        bool pUnit = TryUnit(ps, participantRoot, out pu);
        // If participant has connectors but no tubes, use the reference unit so
        // those connector pieces can still be graded rather than aborting entirely.
        if (!pUnit && pCentre && tUnit) { pu = tu; pUnit = true; }
        r.unitsComparable = tCentre && pCentre && tUnit && pUnit;
        if (!r.unitsComparable)
        {
            r.diagnosticLog.Add("[NOT GRADED] No reliable connector frame: " +
                "both builds need connectors, and the target needs a measurable tube step.");
            return r;
        }
        r.targetUnit = tu;
        r.participantUnit = pu;

        // Detect all physical tube/connector links ONCE per build. The same
        // edge lists feed structural traversal, tie-breaking and final scoring.
        var targetEdges = TargetConnections(ts, targetRoot, tu, settings);
        var participantEdges = TargetConnections(ps, participantRoot, tu, settings);
        r.targetConnections = targetEdges.Count;
        var structural = ApplyConnectedStructuralGrade(r, ps, ts, participantRoot,
            targetRoot, pc, tc, tu, settings, targetEdges, participantEdges, trace);
        int pa = structural.participantAnchor, ta = structural.targetAnchor;
        if (pa < 0 || ta < 0)
        {
            r.unitsComparable = false;
            r.axisEvaluated = false;
            r.structuralAxisCorrect = false;
            r.diagnosticLog.Add("[NOT GRADED] No compatible connector-symmetry alignment; no independent fallback used.");
            return r;
        }
        Quaternion q = structural.rotation;
        Vector3 shift = structural.translation;
        var mappings = structural.properties.mapping;
        r.anchorAlignmentApplied = true;
        r.winningTargetAnchor = ts[ta].name;
        r.winningParticipantAnchor = ps[pa].name;
        r.winningTargetAnchorPath = AnchorHierarchyPath(targetRoot, ts[ta].transform);
        r.winningParticipantAnchorPath = AnchorHierarchyPath(participantRoot, ps[pa].transform);
        r.winningTargetAnchorInstanceID = ts[ta].GetInstanceID();
        r.winningParticipantAnchorInstanceID = ps[pa].GetInstanceID();
        r.winningTargetConnectorIndex = ts.Take(ta + 1).Count(Connector) - 1;
        r.winningTargetChildIndex = ts[ta].transform.GetSiblingIndex();
        r.winningParticipantConnectorIndex = ps.Take(pa + 1).Count(Connector) - 1;
        r.winningParticipantChildIndex = ps[pa].transform.GetSiblingIndex();
        r.winningTargetAnchorWorldPosition = ts[ta].transform.position;
        r.winningParticipantAnchorWorldPosition = ps[pa].transform.position;
        r.alignmentCandidatesEvaluated = structural.candidates;
        r.alignmentResidualSum = structural.residualSum;
        r.alignmentRotation = r.structuralAlignmentRotation;
        r.alignmentTranslation = r.structuralAlignmentTranslation;
        r.diagnosticLog.Add($"[SHARED ALIGNMENT] {structural.candidates} candidate rotations; " +
            $"target={r.winningTargetAnchorPath}, participant={r.winningParticipantAnchorPath}, " +
            $"symmetries={structural.targetRotationOption}/{structural.participantRotationOption}; " +
            $"structural={structural.matchedCount}/{ts.Count}, property pairs={mappings.Count}, " +
            $"colors={structural.properties.colors}, connectors={structural.properties.connectors}, " +
            $"connections={structural.properties.connections}/{r.targetConnections}");

        foreach (var ij in mappings)
        {
            var p = ps[ij.Item1];
            var t = ts[ij.Item2];
            Vector3 tp = Local(targetRoot, t), pp = Local(participantRoot, p);
            Vector3 pNorm = (pp - pc) / tu;
            Vector3 matchedNorm = q * pNorm + shift;
            Vector3 aligned = tc + matchedNorm * tu;
            Quaternion tr = Rotation(targetRoot, t);
            Quaternion pr = q * Rotation(participantRoot, p);
            float distance = Vector3.Distance((tp - tc) / tu, matchedNorm);
            float next = ts.Where(x => Tube(x) == Tube(p) && x != t)
                .Select(x => Vector3.Distance((Local(targetRoot, x) - tc) / tu, matchedNorm))
                .DefaultIfEmpty(float.PositiveInfinity).Min();
            bool ambiguous = !float.IsInfinity(next) &&
                next - distance <= settings.AmbiguityThreshold;
            r.matches.Add(new Pair {
                target = t, participant = p,
                targetPosition = tp, originalParticipantPosition = pp,
                alignedParticipantPosition = aligned,
                targetRotation = tr,
                originalParticipantRotation = Rotation(participantRoot, p),
                alignedParticipantRotation = pr,
                positionError = distance,
                positionCorrect = distance <= settings.PositionTolerance + 1e-5f,
                nextBestDistance = next, ambiguous = ambiguous
            });
        }
        r.missing = ts.Count - r.matches.Count;
        r.extra = ps.Count - r.matches.Count;
        r.geometricPositionMatches = r.matches.Count(x => x.positionCorrect);
        foreach (var t in ts.Where(x => !r.matches.Any(m => m.target == x)))
            r.diagnosticLog.Add("[MISSING] " + t.name);
        foreach (var p in ps.Where(x => !r.matches.Any(m => m.participant == x)))
            r.diagnosticLog.Add("[EXTRA/UNMATCHED] " + p.name);
        foreach (var match in r.matches)
        {
            match.colorCorrect = match.positionCorrect && ColorPass(match.target, match.participant);
            match.connectorCorrect = match.positionCorrect && ConnectorPass(match.target, match.participant);
            match.orientationError = ErrorAngle(match.target, match.participant,
                match.targetRotation, match.alignedParticipantRotation);
            match.orientationCorrect = match.positionCorrect && match.orientationError <= settings.OrientationTolerance;
            r.diagnosticLog.Add($"[PAIR] target={AnchorHierarchyPath(targetRoot, match.target.transform)} ({match.target.pieceType}/{match.target.pieceColor}) " +
                $"participant={AnchorHierarchyPath(participantRoot, match.participant.transform)} ({match.participant.pieceType}/{match.participant.pieceColor}) " +
                $"posErrNormalized={match.positionError:F4} posOK={match.positionCorrect} " +
                $"rotErr={(match.orientationError > 180f ? "n/a" : match.orientationError.ToString("F2"))} " +
                $"rotOK={match.orientationCorrect} colorOK={match.colorCorrect} " +
                $"connectorOK={match.connectorCorrect} ambiguous={match.ambiguous}");
        }
        r.correctColors = r.matches.Count(x => x.colorCorrect);
        r.correctConnectors = r.matches.Count(x => x.connectorCorrect);
        r.correctOrientations = r.matches.Count(x => x.orientationCorrect);

        var finalMap = r.matches.Where(m => m.positionCorrect)
            .ToDictionary(m => m.target, m => m.participant);
        r.correctConnections = ScoreConnections(finalMap, targetEdges, participantEdges, r.connectionLog);
        // All structural pairs must remain identical in the final property map.
        if (finalMap.Count != structural.properties.mapping.Count ||
            r.structuralMatches.Any(m => !finalMap.ContainsKey(m.target) ||
            finalMap[m.target] != m.participant) ||
            r.correctColors != structural.properties.colors ||
            r.correctConnectors != structural.properties.connectors ||
            r.correctConnections != structural.properties.connections ||
            (r.correctColors == 0 && r.correctConnections != 0))
        {
            r.unitsComparable = false;
            r.diagnosticLog.Add("[INVARIANT FAILURE] Final correspondence or scores differ from the winning shared candidate.");
            Debug.LogError("FAST: shared alignment consistency check failed; do not use this grade.");
        }
        return r;
    }

    static bool BetterAlignment(List<Tuple<int, int>> candidate, Quaternion cq,
        List<Tuple<int, int>> current, Quaternion q, List<BuildingPiece> ps, List<BuildingPiece> ts,
        Transform pr, Transform tr, Vector3 pc, Vector3 tc, float pu, float tu)
    {
        if (candidate.Count != current.Count) return candidate.Count > current.Count;
        float candidateMax = 0f, currentMax = 0f;
        float candidateSum = 0f, currentSum = 0f;
        foreach (var pair in candidate)
        {
            float d = Vector3.Distance(cq * ((Local(pr, ps[pair.Item1]) - pc) / pu),
                (Local(tr, ts[pair.Item2]) - tc) / tu);
            candidateMax = Mathf.Max(candidateMax, d);
            candidateSum += d;
        }
        foreach (var pair in current)
        {
            float d = Vector3.Distance(q * ((Local(pr, ps[pair.Item1]) - pc) / pu),
                (Local(tr, ts[pair.Item2]) - tc) / tu);
            currentMax = Mathf.Max(currentMax, d);
            currentSum += d;
        }
        return candidateMax < currentMax - 1e-5f ||
            (Mathf.Abs(candidateMax - currentMax) <= 1e-5f && candidateSum < currentSum - 1e-5f);
    }

    public static void Log(Result r, bool details)
    {
        if (r == null) return;
        if (!r.unitsComparable)
        {
            Debug.Log("========== FAST GRADING ==========\nNOT GRADED: no comparable connector-anchor frame.");
            if (details) foreach (var line in r.diagnosticLog) Debug.Log(line);
            return;
        }
        Debug.Log("========== FAST GRADING ==========\n" +
            "STAGE 1: CONNECTED STRUCTURAL ANALYSIS (one shared alignment; no color credit)\n" +
            $"Candidates tested: {r.structuralCandidatesEvaluated}\n" +
            $"Winning candidate: {r.structuralWinningCandidateNumber}\n" +
            $"Target pivot hierarchy: {r.structuralTargetAnchorPath}\n" +
            $"Participant pivot hierarchy: {r.structuralParticipantAnchorPath}\n" +
            $"Winning target/participant symmetry options: {r.structuralTargetRotationIndex}/{r.structuralParticipantRotationIndex}\n" +
            $"Structural residual: {r.structuralAlignmentResidualSum:F4}\n" +
            $"Connected Structural Pieces: {r.correctPositions}/{r.targetCount} ({r.PositionPercent:F2}%)\n" +
            $"Position-only matches (same structural alignment): {r.geometricPositionMatches}/{r.targetCount}\n" +
            $"Connected structural missing: {r.structuralMissing}\n" +
            $"Structural Axis: {(r.axisEvaluated ? r.structuralAxisError.ToString("F2") + " deg" : "n/a")} " +
            $"({(r.structuralAxisCorrect ? "CORRECT" : "INCORRECT")}; axes {r.targetAxisCount}/{r.participantAxisCount})\n" +
            $"Shared alignment property pairs: {r.matches.Count}, unmatched target: {r.missing}, unmatched participant: {r.extra}\n\n" +
            "STAGE 2: TUBE COLORS\n" +
            $"Tube Colors: {r.correctColors}/{r.targetTubes} ({r.ColorPercent:F2}%)\n\n" +
            "STAGE 3: CONNECTOR TYPES\n" +
            $"Connectors: {r.correctConnectors}/{r.targetConnectors} ({r.ConnectorPercent:F2}%)\n\n" +
            "STAGE 4: INDIVIDUAL ROTATION\n" +
            $"Individual Rotation: {r.correctOrientations}/{r.targetCount} ({r.OrientationPercent:F2}%)\n\n" +
            "STAGE 5: CONNECTIONS (requires correct tube color, connector type, and attachment)\n" +
            $"Connections: {r.correctConnections}/{r.targetConnections} ({r.ConnectionPercent:F2}%)");
        if (details)
        {
            foreach (var line in r.diagnosticLog) Debug.Log(line);
            foreach (var line in r.connectionLog) Debug.Log(line);
        }
    }
}
