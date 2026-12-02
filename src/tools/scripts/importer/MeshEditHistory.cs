using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace DeadlockPlayground.Importer
{
    /// <summary>
    /// Atomic, deep-cloned snapshot of all non-destructive mesh editing state across both
    /// imported submeshes and vanilla hero meshes (sculpt deltas, topology expansion ops,
    /// triangle cut masks, per-mesh scale/flare parameters, and stable SurfaceKey-indexed face selection).
    /// </summary>
    public sealed class MeshEditHistorySnapshot
    {
        public string ActionLabel { get; set; } = "Mesh Edit";

        // Imported mesh state
        public Dictionary<string, Dictionary<int, Vector3>> ImportedSculptDeltas { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<MeshExpansionOp> ImportedExpansionOps { get; set; } = new();
        public Dictionary<string, int[]> ImportedCutMasks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Vector3> PerMeshScaleXyz { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> PerMeshBottomFlare { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> PerMeshTopFlare { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> PerMeshInflateMeters { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public float GlobalBottomFlare { get; set; }
        public float GlobalTopFlare { get; set; }
        public float GlobalInflateMeters { get; set; }

        // Vanilla hero mesh state
        public Dictionary<string, Dictionary<int, Vector3>> VanillaSculptDeltas { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<MeshExpansionOp> VanillaExpansionOps { get; set; } = new();
        public Dictionary<string, int[]> VanillaCutMasks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Vector3> VanillaScaleXyz { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> VanillaBottomFlare { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> VanillaTopFlare { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> VanillaInflateMeters { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        // Active face selection keyed by stable SurfaceKey (never transient cache references)
        public Dictionary<string, int[]> SelectedFacesBySurfaceKey { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public int SelectedBoundaryLoopIdx { get; set; }

        public static Dictionary<string, Dictionary<int, Vector3>> DeepCloneDeltas(
            Dictionary<string, Dictionary<int, Vector3>> src)
        {
            var dst = new Dictionary<string, Dictionary<int, Vector3>>(StringComparer.OrdinalIgnoreCase);
            if (src == null) return dst;
            foreach (var (k, v) in src)
            {
                if (!string.IsNullOrEmpty(k) && v != null && v.Count > 0)
                    dst[k] = new Dictionary<int, Vector3>(v);
            }
            return dst;
        }

        public static List<MeshExpansionOp> DeepCloneOps(List<MeshExpansionOp> src)
        {
            var dst = new List<MeshExpansionOp>();
            if (src == null) return dst;
            foreach (var op in src)
            {
                if (op != null) dst.Add(op.Clone());
            }
            return dst;
        }

        public static Dictionary<string, int[]> DeepCloneMasks(Dictionary<string, int[]> src)
        {
            var dst = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            if (src == null) return dst;
            foreach (var (k, v) in src)
            {
                if (!string.IsNullOrEmpty(k) && v != null && v.Length > 0)
                    dst[k] = (int[])v.Clone();
            }
            return dst;
        }

        public static Dictionary<string, int[]> DeepCloneFaceSelection(Dictionary<string, HashSet<int>> src)
        {
            var dst = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            if (src == null) return dst;
            foreach (var (k, set) in src)
            {
                if (!string.IsNullOrEmpty(k) && set != null && set.Count > 0)
                    dst[k] = set.ToArray();
            }
            return dst;
        }

        public MeshEditHistorySnapshot Clone(string overrideLabel = null)
        {
            var copy = new MeshEditHistorySnapshot
            {
                ActionLabel = string.IsNullOrWhiteSpace(overrideLabel) ? ActionLabel : overrideLabel,
                ImportedSculptDeltas = DeepCloneDeltas(ImportedSculptDeltas),
                ImportedExpansionOps = DeepCloneOps(ImportedExpansionOps),
                ImportedCutMasks = DeepCloneMasks(ImportedCutMasks),
                PerMeshScaleXyz = new Dictionary<string, Vector3>(PerMeshScaleXyz, StringComparer.OrdinalIgnoreCase),
                PerMeshBottomFlare = new Dictionary<string, float>(PerMeshBottomFlare, StringComparer.OrdinalIgnoreCase),
                PerMeshTopFlare = new Dictionary<string, float>(PerMeshTopFlare, StringComparer.OrdinalIgnoreCase),
                PerMeshInflateMeters = new Dictionary<string, float>(PerMeshInflateMeters, StringComparer.OrdinalIgnoreCase),
                GlobalBottomFlare = GlobalBottomFlare,
                GlobalTopFlare = GlobalTopFlare,
                GlobalInflateMeters = GlobalInflateMeters,
                VanillaSculptDeltas = DeepCloneDeltas(VanillaSculptDeltas),
                VanillaExpansionOps = DeepCloneOps(VanillaExpansionOps),
                VanillaCutMasks = DeepCloneMasks(VanillaCutMasks),
                VanillaScaleXyz = new Dictionary<string, Vector3>(VanillaScaleXyz, StringComparer.OrdinalIgnoreCase),
                VanillaBottomFlare = new Dictionary<string, float>(VanillaBottomFlare, StringComparer.OrdinalIgnoreCase),
                VanillaTopFlare = new Dictionary<string, float>(VanillaTopFlare, StringComparer.OrdinalIgnoreCase),
                VanillaInflateMeters = new Dictionary<string, float>(VanillaInflateMeters, StringComparer.OrdinalIgnoreCase),
                SelectedFacesBySurfaceKey = DeepCloneMasks(SelectedFacesBySurfaceKey),
                SelectedBoundaryLoopIdx = SelectedBoundaryLoopIdx
            };
            return copy;
        }
    }

    /// <summary>
    /// Unified 40-step Undo/Redo history manager for all Mesh Editor operations
    /// (Brush Sculpt, Face Edit, Extrude/Graft/Fill/Flip, Scale/Fit, Cut, and Reset).
    /// </summary>
    public sealed class MeshEditHistoryManager
    {
        public int MaxSteps { get; }
        private readonly List<MeshEditHistorySnapshot> _undoStack = new();
        private readonly List<MeshEditHistorySnapshot> _redoStack = new();

        public MeshEditHistoryManager(int maxSteps = 40)
        {
            MaxSteps = Math.Clamp(maxSteps, 5, 200);
        }

        public bool CanUndo => _undoStack.Count > 0;
        public bool CanRedo => _redoStack.Count > 0;
        public int UndoCount => _undoStack.Count;
        public int RedoCount => _redoStack.Count;
        public string NextUndoLabel => _undoStack.Count > 0 ? _undoStack[^1].ActionLabel : "";
        public string NextRedoLabel => _redoStack.Count > 0 ? _redoStack[^1].ActionLabel : "";

        /// <summary>
        /// Pushes the state BEFORE a mutation onto the Undo stack and clears the Redo stack.
        /// </summary>
        public void PushBeforeMutation(MeshEditHistorySnapshot beforeSnapshot, string actionLabel)
        {
            if (beforeSnapshot == null) return;
            beforeSnapshot.ActionLabel = string.IsNullOrWhiteSpace(actionLabel) ? "Mesh Edit" : actionLabel;
            _undoStack.Add(beforeSnapshot);
            if (_undoStack.Count > MaxSteps)
                _undoStack.RemoveAt(0);
            _redoStack.Clear();
        }

        public bool TryUndo(
            MeshEditHistorySnapshot currentSnapshot,
            out MeshEditHistorySnapshot restoredSnapshot,
            out string undoneActionLabel)
        {
            restoredSnapshot = null;
            undoneActionLabel = "";
            if (_undoStack.Count == 0) return false;

            var prev = _undoStack[^1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            undoneActionLabel = prev.ActionLabel;

            if (currentSnapshot != null)
            {
                currentSnapshot.ActionLabel = undoneActionLabel;
                _redoStack.Add(currentSnapshot);
                if (_redoStack.Count > MaxSteps)
                    _redoStack.RemoveAt(0);
            }

            restoredSnapshot = prev;
            return true;
        }

        public bool TryRedo(
            MeshEditHistorySnapshot currentSnapshot,
            out MeshEditHistorySnapshot restoredSnapshot,
            out string redoneActionLabel)
        {
            restoredSnapshot = null;
            redoneActionLabel = "";
            if (_redoStack.Count == 0) return false;

            var next = _redoStack[^1];
            _redoStack.RemoveAt(_redoStack.Count - 1);
            redoneActionLabel = next.ActionLabel;

            if (currentSnapshot != null)
            {
                currentSnapshot.ActionLabel = redoneActionLabel;
                _undoStack.Add(currentSnapshot);
                if (_undoStack.Count > MaxSteps)
                    _undoStack.RemoveAt(0);
            }

            restoredSnapshot = next;
            return true;
        }

        public void Clear()
        {
            _undoStack.Clear();
            _redoStack.Clear();
        }
    }
}

