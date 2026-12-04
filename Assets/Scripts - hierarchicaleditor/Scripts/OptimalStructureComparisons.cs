using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;
using UnityEngine;

// Filename can remain OptimalStructureComparisons.cs; existing Unity component class stays unchanged.
public class OptimalStructureComparisons : MonoBehaviour
{
    [Header("Builds")]
    [SerializeField] private Transform targetBuildRoot;
    [SerializeField] private Transform participantBuildRoot;
    [Header("Shared Grading Settings - must match BuildGrader")]
    [SerializeField] private FASTSharedGrading.Settings gradingSettings = new FASTSharedGrading.Settings();
    [Header("Output")]
    [SerializeField] private string comparisonFolderName = "FAST_Comparisons";
    [SerializeField] private bool addTimestampToFileName = false;
    [SerializeField] private bool verboseLog = true;
    public FASTSharedGrading.Result LastResult {get;private set;}
    static string F(float f) => f.ToString("R",CultureInfo.InvariantCulture);
    static string V(Vector3 v) => F(v.x)+","+F(v.y)+","+F(v.z);
    static string Q(Quaternion q) => F(q.x)+","+F(q.y)+","+F(q.z)+","+F(q.w);
    static string Safe(string s)
    {
        foreach(char c in Path.GetInvalidFileNameChars())s=s.Replace(c,'_');
        return s.Replace(' ','_');
    }
    // Match the existing project-relative comparison output directory.
    private string ComparisonFolderPath()
    {
        string name = string.IsNullOrEmpty(comparisonFolderName)
            ? "FAST_Structure_Comparisons"
            : comparisonFolderName.Trim();

        return Path.Combine(name);
    }


    public FASTSharedGrading.Result GenerateComparison()
    {
        if (targetBuildRoot == null || participantBuildRoot == null)
        {
            Debug.LogError("FAST: assign both build roots before comparing.");
            LastResult = null;
            return null;
        }

        LastResult=FASTSharedGrading.Grade(targetBuildRoot,participantBuildRoot,gradingSettings);

        if (LastResult != null && !LastResult.unitsComparable)
            Debug.LogWarning("FAST: result is NOT GRADED - no valid shared alignment or a consistency check failed. " +
                "The report is marked NOT_GRADED; do not use its scores.");

        return LastResult;
    }
    [ContextMenu("Compare Structures")]
    public void CompareStructures()
    {
        var r=GenerateComparison();
        if(r==null)return;
        FASTSharedGrading.Log(r,verboseLog);
        SaveResult(r);
    }
    private void SaveResult(FASTSharedGrading.Result r)
    {
        if (r == null)
        {
            Debug.LogError("FAST: nothing to save - the comparison returned no result.");
            return;
        }

        string folder = ComparisonFolderPath();
        Directory.CreateDirectory(folder);
        string file=Safe(targetBuildRoot.name)+"_vs_"+Safe(participantBuildRoot.name);
        if(addTimestampToFileName)file+="_"+DateTime.Now.ToString("yyyyMMdd_HHmmss");
        file+=".txt";
        var sb=new StringBuilder();
        sb.AppendLine("FAST_OPTIMAL_STRUCTURE_COMPARISON");
        sb.AppendLine("TargetRoot="+targetBuildRoot.name);
        sb.AppendLine("ParticipantRoot="+participantBuildRoot.name);
        sb.AppendLine("AlignmentMode=SharedConnectedStructuralAlignmentForAllScores");
        sb.AppendLine("StructuralAlignmentMode=ConnectorSpecificConnectedAttachmentGraph");
        sb.AppendLine("AlignmentRotation="+Q(r.alignmentRotation));
        sb.AppendLine("AlignmentTranslation="+V(r.alignmentTranslation));
        sb.AppendLine("TargetUnit="+F(r.targetUnit));
        sb.AppendLine("ParticipantUnit="+F(r.participantUnit));
        sb.AppendLine("UnitsComparable="+r.unitsComparable);
        sb.AppendLine("GradeStatus="+(r.unitsComparable ? "GRADED" : "NOT_GRADED"));
        sb.AppendLine("TargetPieces="+r.targetCount);
        sb.AppendLine("ParticipantPieces="+r.participantCount);
        sb.AppendLine("MatchedPieces="+r.matches.Count);
        sb.AppendLine("MissingPieces="+r.missing);
        sb.AppendLine("ExtraPieces="+r.extra);
        sb.AppendLine("CorrectStructuralPositions="+r.correctPositions);
        sb.AppendLine("TargetStructuralPositions="+r.targetCount);
        sb.AppendLine("StructureAccuracyPercent="+F(r.PositionPercent));
        sb.AppendLine("StructuralMatchedPieces="+r.structurallyMatchedPieces);
        sb.AppendLine("StructuralMissingPieces="+r.structuralMissing);
        sb.AppendLine("PositionMatchesInSharedStructuralAlignment="+r.geometricPositionMatches);
        sb.AppendLine("StructuralCandidatesEvaluated="+r.structuralCandidatesEvaluated);
        sb.AppendLine("StructuralWinningCandidateNumber="+r.structuralWinningCandidateNumber);
        sb.AppendLine("StructuralCandidatesTruncated="+r.structuralCandidatesTruncated);
        sb.AppendLine("StructuralTargetPivotHierarchy="+r.structuralTargetAnchorPath);
        sb.AppendLine("StructuralParticipantPivotHierarchy="+r.structuralParticipantAnchorPath);
        sb.AppendLine("StructuralTargetRotationOption="+r.structuralTargetRotationIndex);
        sb.AppendLine("StructuralParticipantRotationOption="+r.structuralParticipantRotationIndex);
        sb.AppendLine("StructuralAlignmentRotation="+Q(r.structuralAlignmentRotation));
        sb.AppendLine("StructuralAlignmentTranslation="+V(r.structuralAlignmentTranslation));
        sb.AppendLine("StructuralResidualSum="+F(r.structuralAlignmentResidualSum));
        foreach (var match in r.structuralMatches)
        {
            sb.AppendLine("STRUCTURAL_MATCH");
            sb.AppendLine("TargetPath="+FASTSharedGrading.AnchorHierarchyPath(targetBuildRoot, match.target.transform));
            sb.AppendLine("ParticipantPath="+FASTSharedGrading.AnchorHierarchyPath(participantBuildRoot, match.participant.transform));
            sb.AppendLine("TargetType="+match.target.pieceType);
            sb.AppendLine("ParticipantType="+match.participant.pieceType);
            sb.AppendLine("NormalizedPositionError="+F(match.positionError));
            sb.AppendLine("ConnectorRotationErrorDegrees="+F(match.connectorRotationError));
            sb.AppendLine("END_STRUCTURAL_MATCH");
        }
        sb.AppendLine("PROPERTY_MATCHES_BEGIN");
        sb.AppendLine("TubeColorAccuracyPercent="+F(r.ColorPercent));
        sb.AppendLine("ConnectorAccuracyPercent="+F(r.ConnectorPercent));
        sb.AppendLine("OrientationAccuracyPercent="+F(r.OrientationPercent));
        sb.AppendLine("ConnectionAccuracyPercent="+F(r.ConnectionPercent));
        sb.AppendLine("CorrectTubeColors="+r.correctColors);
        sb.AppendLine("TargetTubeCount="+r.targetTubes);
        sb.AppendLine("CorrectConnectors="+r.correctConnectors);
        sb.AppendLine("TargetConnectorCount="+r.targetConnectors);
        sb.AppendLine("CorrectConnections="+r.correctConnections);
        sb.AppendLine("TargetConnectionCount="+r.targetConnections);
        foreach(var m in r.matches)
        {
            sb.AppendLine("MATCH");
            sb.AppendLine("TargetName="+m.target.name);
            sb.AppendLine("TargetPath="+FASTSharedGrading.AnchorHierarchyPath(targetBuildRoot,m.target.transform));
            sb.AppendLine("ParticipantName="+m.participant.name);
            sb.AppendLine("ParticipantPath="+FASTSharedGrading.AnchorHierarchyPath(participantBuildRoot,m.participant.transform));
            sb.AppendLine("TargetType="+m.target.pieceType);
            sb.AppendLine("ParticipantType="+m.participant.pieceType);
            sb.AppendLine("TargetColor="+m.target.pieceColor);
            sb.AppendLine("ParticipantColor="+m.participant.pieceColor);
            sb.AppendLine("TargetPosition="+V(m.targetPosition));
            sb.AppendLine("OriginalParticipantPosition="+V(m.originalParticipantPosition));
            sb.AppendLine("AlignedParticipantPosition="+V(m.alignedParticipantPosition));
            sb.AppendLine("TargetRotation="+Q(m.targetRotation));
            sb.AppendLine("OriginalParticipantRotation="+Q(m.originalParticipantRotation));
            sb.AppendLine("AlignedParticipantRotation="+Q(m.alignedParticipantRotation));
            sb.AppendLine("PositionError="+F(m.positionError));
            sb.AppendLine("PositionCorrect="+m.positionCorrect);
            sb.AppendLine("OrientationErrorDegrees="+F(m.orientationError));
            sb.AppendLine("OrientationCorrect="+m.orientationCorrect);
            sb.AppendLine("PropertyGeometricPositionCorrect="+m.positionCorrect);
            sb.AppendLine("ColorCorrect="+m.colorCorrect);
            sb.AppendLine("ConnectorCorrect="+m.connectorCorrect);
            sb.AppendLine("CorrespondenceAmbiguous="+m.ambiguous);
            sb.AppendLine("END_MATCH");
        }
        sb.AppendLine("PROPERTY_MATCHES_END");
        sb.AppendLine("STRUCTURAL_DIAGNOSTICS_BEGIN");
        foreach (var entry in r.diagnosticLog)
            if (entry.StartsWith("[STRUCTURAL") || entry.StartsWith("[SHARED ALIGNMENT") ||
                entry.StartsWith("[NOT GRADED") || entry.StartsWith("[INVARIANT FAILURE")) sb.AppendLine(entry);
        sb.AppendLine("STRUCTURAL_DIAGNOSTICS_END");
        sb.AppendLine("CONNECTION_DETAILS_BEGIN");
        foreach (var entry in r.connectionLog) sb.AppendLine(entry);
        sb.AppendLine("CONNECTION_DETAILS_END");
        string path=Path.Combine(folder,file);
        try
        {
            File.WriteAllText(path,sb.ToString());
            Debug.Log("FAST comparison saved to: "+path);
        }
        catch(Exception e)
        {
            // A failed write must not look like a successful comparison.
            Debug.LogError("FAST comparison could not be written to "+path+" - "+e.Message);
        }
    }
    [ContextMenu("Show Comparison Folder")]
    public void ShowComparisonFolder()
    {
        // Display the resolved path without changing the relative save location.
        string folder = Path.GetFullPath(ComparisonFolderPath());

        Debug.Log("FAST comparison folder: " + folder);
        Debug.Log("Exists: " + Directory.Exists(folder));
    }
}
