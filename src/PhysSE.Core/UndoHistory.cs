using System.Collections.Generic;

namespace PhysSE.Core
{
    /// <summary>
    /// シーン状態 DTO のディープクローンに基づく Undo / Redo スタック。
    /// </summary>
    public sealed class UndoHistory
    {
        private readonly List<PhysSESceneState> _undoStack = new List<PhysSESceneState>();
        private readonly List<PhysSESceneState> _redoStack = new List<PhysSESceneState>();
        private readonly int _maxEntries;

        public UndoHistory(int maxEntries = 64)
        {
            _maxEntries = maxEntries < 4 ? 4 : maxEntries;
        }

        public bool CanUndo => _undoStack.Count > 0;
        public bool CanRedo => _redoStack.Count > 0;
        public int UndoCount => _undoStack.Count;
        public int RedoCount => _redoStack.Count;

        public void PushSnapshot(PhysSESceneState currentBeforeEdit)
        {
            if (currentBeforeEdit == null) return;
            _undoStack.Add(currentBeforeEdit.Clone());
            if (_undoStack.Count > _maxEntries)
                _undoStack.RemoveAt(0);
            _redoStack.Clear();
        }

        public PhysSESceneState Undo(PhysSESceneState currentState)
        {
            if (!CanUndo) return currentState;
            int idx = _undoStack.Count - 1;
            var prev = _undoStack[idx];
            _undoStack.RemoveAt(idx);
            if (currentState != null)
                _redoStack.Add(currentState.Clone());
            return prev.Clone();
        }

        public PhysSESceneState Redo(PhysSESceneState currentState)
        {
            if (!CanRedo) return currentState;
            int idx = _redoStack.Count - 1;
            var next = _redoStack[idx];
            _redoStack.RemoveAt(idx);
            if (currentState != null)
                _undoStack.Add(currentState.Clone());
            return next.Clone();
        }

        public void Clear()
        {
            _undoStack.Clear();
            _redoStack.Clear();
        }
    }
}
