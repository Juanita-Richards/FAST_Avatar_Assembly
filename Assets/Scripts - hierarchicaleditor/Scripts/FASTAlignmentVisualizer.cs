using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using PlayStructure;

// Read-only playback of the actual search trace. No BuildingPiece, collider,
// rigidbody, joint, or interaction scripts are instantiated on the preview.
[DisallowMultipleComponent]
public class FASTAlignmentVisualizer : MonoBehaviour
{
    public enum PlaybackMode { AllCandidates, ImprovingOnly, WinnerOnly }

    [Header("Use the same roots and settings as BuildGrader")]
    [SerializeField] private BuildGrader buildGrader;
    [Header("Playback")]
    [Tooltip("Connected Structural is the official grade. Geometric Property is the legacy 24-orientation debug preview only.")]
    [SerializeField] private FASTSharedGrading.AlignmentSearch alignmentSearch =
        FASTSharedGrading.AlignmentSearch.ConnectedStructural;
    [SerializeField] private PlaybackMode playbackMode = PlaybackMode.AllCandidates;
    [SerializeField, Min(0f)] private float secondsPerCandidate = 0.25f;
    [SerializeField, Min(0f)] private float transitionSeconds = 0.1f;
    [SerializeField] private bool playOnStart = false;
    [SerializeField] private bool removePreviewAtEnd = false;
    [Header("Appearance")]
    [Tooltip("Optional. Leave empty to retain the participant's original mesh materials.")]
    [SerializeField] private Material previewMaterial;
    [SerializeField] private bool showGameViewStatus = true;
    [SerializeField] private bool showPivotMarkers = true;
    [SerializeField] private bool showMatchedMarkers = true;
    [SerializeField, Min(0.001f)] private float markerRadius = 0.025f;

    private Transform ghost;
    private Transform target;
    private Coroutine playback;
    private FASTSharedGrading.AlignmentCandidate current;
    private int totalCandidates;
    private string status = "Ready";
    private bool transitioning;
    public FASTSharedGrading.Result LastResult { get; private set; }

    private void Start()
    {
        if (playOnStart) PlayAlignment();
    }

    [ContextMenu("Play Alignment")]
    public void PlayAlignment()
    {
        if (!Application.isPlaying)
        {
            Debug.LogWarning("FAST visualization: enter Play Mode first.", this);
            return;
        }
        if (!isActiveAndEnabled) return;
        StopAlignment();
        if (buildGrader == null) buildGrader = GetComponent<BuildGrader>();
        if (buildGrader == null || buildGrader.TargetBuildRoot == null ||
            buildGrader.ParticipantBuildRoot == null)
        {
            Debug.LogError("FAST visualization: assign a BuildGrader with both build roots.", this);
            return;
        }
        target = buildGrader.TargetBuildRoot;
        Transform participant = buildGrader.ParticipantBuildRoot;
        if (target == participant || target.IsChildOf(participant) || participant.IsChildOf(target))
        {
            Debug.LogError("FAST visualization: target and participant roots must be separate.", this);
            return;
        }
        LastResult = null;
        playback = StartCoroutine(RecordAndPlay(target, participant));
    }

    private IEnumerator RecordAndPlay(Transform targetRoot, Transform participantRoot)
    {
        var selectedSearch = alignmentSearch;
        bool geometric = selectedSearch == FASTSharedGrading.AlignmentSearch.GeometricProperty;
        status = geometric ? "Recording 24-orientation debug candidates (not grading)..." : "Recording actual grading candidates...";
        yield return null; // Let the status render before the synchronous grading pass.
        if (targetRoot == null || participantRoot == null)
        {
            status = "Build root missing";
            playback = null;
            yield break;
        }
        var trace = new List<FASTSharedGrading.AlignmentCandidate>();
        try
        {
            if (geometric)
                trace = FASTSharedGrading.TraceGeometricDebug(targetRoot, participantRoot, buildGrader.GradingSettings);
            else
                LastResult = FASTSharedGrading.Grade(targetRoot, participantRoot,
                    buildGrader.GradingSettings, trace);
        }
        catch (System.Exception exception)
        {
            Debug.LogException(exception, this);
            status = "Grading failed";
            playback = null;
        }
        if (playback == null) yield break;
        if (!geometric && (LastResult == null || !LastResult.unitsComparable))
        {
            status = "No comparable alignment";
            playback = null;
            yield break;
        }
        var candidates = trace.Where(c => c.search == selectedSearch).ToList();
        totalCandidates = candidates.Count;
        var winner = candidates.LastOrDefault(c => c.improved);
        if (winner == null)
        {
            status = "No valid winning alignment";
            playback = null;
            yield break;
        }
        // Official playback must end at the exact pose and scores used for grading.
        // The legacy debug trace has no grading Result and cannot affect it.
        if (!geometric && (winner.matchedCount != LastResult.correctPositions ||
            totalCandidates != LastResult.structuralCandidatesEvaluated ||
            winner.candidateNumber != LastResult.structuralWinningCandidateNumber ||
            winner.propertyMatches != LastResult.geometricPositionMatches ||
            winner.correctColors != LastResult.correctColors ||
            winner.correctConnectors != LastResult.correctConnectors ||
            winner.correctConnections != LastResult.correctConnections ||
            Quaternion.Angle(winner.rotation, LastResult.alignmentRotation) > 0.01f ||
            Vector3.Distance(winner.translation, LastResult.alignmentTranslation) > 0.0001f))
        {
            Debug.LogError("FAST preview: trace and final grade differ; playback cancelled.", this);
            status = "Alignment verification failed";
            playback = null;
            yield break;
        }
        // This duplicates only the mesh hierarchy, not gameplay components.
        ghost = new GameObject("FAST Alignment Preview (mesh only)").transform;
        ghost.SetParent(targetRoot, false);
        int meshCount = CopyMeshes(participantRoot, ghost, false);
        if (meshCount == 0)
            Debug.LogWarning("FAST visualization: no active MeshFilter/MeshRenderer pairs found. " +
                "Only the Scene-view markers will be visible.", this);
        // Start at the participant's original pose relative to the target.
        ghost.localPosition = targetRoot.InverseTransformPoint(participantRoot.position);
        ghost.localRotation = Quaternion.Inverse(targetRoot.rotation) * participantRoot.rotation;
        ghost.localScale = Vector3.one;

        var sequence = playbackMode == PlaybackMode.WinnerOnly
            ? new List<FASTSharedGrading.AlignmentCandidate> { winner }
            : playbackMode == PlaybackMode.ImprovingOnly
                ? candidates.Where(c => c.improved).ToList() : candidates;
        foreach (var candidate in sequence)
        {
            if (ghost == null || target == null) { playback = null; yield break; }
            status = "Replaying candidate";
            yield return MovePreview(candidate);
            yield return new WaitForSecondsRealtime(Mathf.Max(0f, secondsPerCandidate));
        }
        // The final tested candidate need not be the winner.
        if (current != winner && ghost != null)
        {
            status = "Returning to winner";
            yield return MovePreview(winner);
        }
        status = geometric ? "Debug winner (not used for grading)" : "Winning grading alignment";
        Debug.Log($"FAST preview winner: {winner.search}, candidate {winner.candidateNumber}/{totalCandidates}, " +
            $"matches {winner.matchedCount}/{winner.targetCount}, orientation index {winner.orientationIndex}, " +
            $"structural symmetry options {winner.targetRotationIndex}/{winner.participantRotationIndex}", this);
        if (removePreviewAtEnd)
        {
            yield return new WaitForSecondsRealtime(Mathf.Max(0f, secondsPerCandidate));
            ClearPreview();
            status = "Finished (preview removed)";
        }
        playback = null;
    }

    private IEnumerator MovePreview(FASTSharedGrading.AlignmentCandidate candidate)
    {
        current = candidate;
        if (ghost == null) yield break;
        Vector3 startPosition = ghost.localPosition;
        Quaternion startRotation = ghost.localRotation;
        Vector3 startScale = ghost.localScale;
        Vector3 endScale = Vector3.one * candidate.scale;
        float duration = Mathf.Max(0f, transitionSeconds);
        float elapsed = 0f;
        transitioning = duration > 0f;
        while (elapsed < duration && ghost != null)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
            ghost.localPosition = Vector3.Lerp(startPosition, candidate.translation, t);
            ghost.localRotation = Quaternion.Slerp(startRotation, candidate.rotation, t);
            ghost.localScale = Vector3.Lerp(startScale, endScale, t);
            yield return null;
        }
        if (ghost != null)
        {
            ghost.localPosition = candidate.translation;
            ghost.localRotation = candidate.rotation;
            ghost.localScale = endScale;
        }
        transitioning = false;
    }

    private int CopyMeshes(Transform source, Transform destination, bool insideGradablePiece)
    {
        // A build root may contain non-assembly renderers; copy only gradable piece subtrees.
        var piece = source.GetComponent<BuildingPiece>();
        if (piece != null) insideGradablePiece = FASTSharedGrading.Gradable(piece);
        int count = 0;
        var filter = source.GetComponent<MeshFilter>();
        var renderer = source.GetComponent<MeshRenderer>();
        if (insideGradablePiece && filter != null && filter.sharedMesh != null && renderer != null &&
            renderer.enabled && source.gameObject.activeInHierarchy)
        {
            destination.gameObject.layer = source.gameObject.layer;
            destination.gameObject.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            var copy = destination.gameObject.AddComponent<MeshRenderer>();
            var materials = renderer.sharedMaterials;
            if (previewMaterial != null)
                for (int i = 0; i < materials.Length; i++) materials[i] = previewMaterial;
            copy.sharedMaterials = materials;
            copy.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            copy.receiveShadows = false;
            if (previewMaterial == null)
            {
                var block = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(block);
                copy.SetPropertyBlock(block);
                for (int i = 0; i < materials.Length; i++)
                {
                    block.Clear();
                    renderer.GetPropertyBlock(block, i);
                    if (!block.isEmpty) copy.SetPropertyBlock(block, i);
                }
            }
            count++;
        }
        foreach (Transform child in source)
        {
            var childCopy = new GameObject(child.name).transform;
            childCopy.SetParent(destination, false);
            childCopy.localPosition = child.localPosition;
            childCopy.localRotation = child.localRotation;
            childCopy.localScale = child.localScale;
            count += CopyMeshes(child, childCopy, insideGradablePiece);
        }
        return count;
    }

    [ContextMenu("Stop / Remove Alignment Preview")]
    public void StopAlignment()
    {
        if (playback != null) StopCoroutine(playback);
        playback = null;
        ClearPreview();
        status = "Ready";
    }

    private void ClearPreview()
    {
        if (ghost != null)
        {
            ghost.gameObject.SetActive(false);
            if (Application.isPlaying) Destroy(ghost.gameObject);
        }
        ghost = null;
        current = null;
        transitioning = false;
    }

    private void OnDisable() { StopAlignment(); }

    private void OnDrawGizmos()
    {
        if (ghost == null || target == null || current == null) return;
        if (showPivotMarkers)
        {
            Vector3 a = target.TransformPoint(current.targetPivotLocal);
            Vector3 b = ghost.TransformPoint(current.participantPivotLocal);
            Gizmos.color = Color.cyan;
            Gizmos.DrawWireSphere(a, markerRadius * 1.8f);
            Gizmos.color = Color.magenta;
            Gizmos.DrawWireSphere(b, markerRadius * 1.4f);
            Gizmos.DrawLine(a, b);
        }
        if (showMatchedMarkers && !transitioning && current.matchedParticipantLocal != null)
        {
            Gizmos.color = Color.green;
            foreach (Vector3 position in current.matchedParticipantLocal)
                Gizmos.DrawWireSphere(ghost.TransformPoint(position), markerRadius);
        }
    }

    private void OnGUI()
    {
        if (!showGameViewStatus || !Application.isPlaying || (playback == null && current == null)) return;
        GUILayout.BeginArea(new Rect(12, 12, Mathf.Min(520, Screen.width - 24), 315), GUI.skin.box);
        GUILayout.Label("FAST ALIGNMENT — " + status);
        if (current != null)
        {
            GUILayout.Label((current.search == FASTSharedGrading.AlignmentSearch.GeometricProperty
                ? "24-orientation DEBUG ONLY" : "Connected Structural — official grading") +
                " | Candidate " + current.candidateNumber + "/" + totalCandidates);
            GUILayout.Label("Target pivot: " + current.targetPivotPath);
            GUILayout.Label("Participant pivot: " + current.participantPivotPath);
            GUILayout.Label(current.search == FASTSharedGrading.AlignmentSearch.GeometricProperty
                ? "Orientation index: " + current.orientationIndex + " / 23"
                : "Target / participant symmetry: " + current.targetRotationIndex + " / " + current.participantRotationIndex);
            GUILayout.Label("Matches: " + current.matchedCount + "/" + current.targetCount +
                (current.rejected ? " (rejected)" : current.truncated ? " (search truncated)" : ""));
            if (current.search == FASTSharedGrading.AlignmentSearch.ConnectedStructural && !current.rejected)
                GUILayout.Label($"Property pairs: {current.propertyMatches} | Colors: {current.correctColors} | " +
                    $"Connectors: {current.correctConnectors} | Connections: {current.correctConnections}");
            GUILayout.Label("Residual: " + current.residual.ToString("F4") +
                (current.improved ? " | New best at this step" : ""));
        }
        if (GUILayout.Button("Stop / Remove Preview")) StopAlignment();
        GUILayout.EndArea();
    }
}
