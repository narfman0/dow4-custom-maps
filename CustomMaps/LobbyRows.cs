using System.Collections.Generic;

namespace DoW4CustomMaps
{
    /// <summary>What a lobby refresh does to one row.</summary>
    internal enum LobbyRowOpKind
    {
        /// <summary>Remove the row at the index.</summary>
        RemoveAt,

        /// <summary>Append a new row.</summary>
        Add,

        /// <summary>Replace the row at the index with a new one.</summary>
        Replace,
    }

    /// <summary>One step of a lobby row refresh.</summary>
    /// <param name="Kind">What to do.</param>
    /// <param name="Index">The row's index; for Add, the index the new row ends up at.</param>
    internal readonly record struct LobbyRowOp(LobbyRowOpKind Kind, int Index);

    /// <summary>
    /// Row logic for lobbies with more than six slots, free of game types so it can be unit tested. The game's
    /// RefreshPlayerSlots trims the list to six rows on every refresh; this plans the same steps for the map's own
    /// row count and leaves rows that are already right alone.
    /// </summary>
    internal static class LobbyRows
    {
        /// <summary>Rows the game keeps outside The Last Stand.</summary>
        internal const int GameRows = 6;

        /// <summary>Upper limit on the rows the plugin asks for.</summary>
        internal const int MaxRows = 12;

        /// <summary>
        /// Blank rows after the last player row. Row menus open downward, so these let the last row scroll up far
        /// enough for its menu to fit on screen.
        /// </summary>
        internal const int PaddingRows = 2;

        /// <summary>True when the plugin manages the rows: outside The Last Stand, with more than six slots.</summary>
        internal static bool ShouldTakeOver(bool isTls, int visibleSlots)
        {
            return !isTls && visibleSlots > GameRows;
        }

        /// <summary>
        /// True when the players panel should stay open because a row menu is open. Only for lobbies with more than
        /// six rows, where the last rows open their menus below the panel.
        /// </summary>
        internal static bool KeepPanelOpen(int rowCount, bool anyMenuOpen)
        {
            return rowCount > GameRows && anyMenuOpen;
        }

        /// <summary>Rows for a map: one per slot plus the padding, clamped to GameRows..MaxRows.</summary>
        internal static int TargetRows(int visibleSlots)
        {
            var target = visibleSlots + PaddingRows;
            if (target < GameRows)
            {
                target = GameRows;
            }

            return target > MaxRows ? MaxRows : target;
        }

        /// <summary>True for player rows; rows from the slot count on are blank padding.</summary>
        internal static bool IsPlayerRow(int index, int visibleSlots)
        {
            return index < visibleSlots;
        }

        /// <summary>
        /// The steps that bring the list to <paramref name="target"/> rows, in the game's order: trim from the end,
        /// then add missing rows and replace rows of the wrong type. Rows that are already right are not touched.
        /// </summary>
        /// <param name="rowHasRightType">For each current row, whether it has the type it should have.</param>
        /// <param name="target">How many rows the list should have.</param>
        internal static List<LobbyRowOp> Plan(IReadOnlyList<bool> rowHasRightType, int target)
        {
            var ops = new List<LobbyRowOp>();
            for (var i = rowHasRightType.Count - 1; i >= target; i--)
            {
                ops.Add(new LobbyRowOp(LobbyRowOpKind.RemoveAt, i));
            }

            for (var i = 0; i < target; i++)
            {
                if (i >= rowHasRightType.Count)
                {
                    ops.Add(new LobbyRowOp(LobbyRowOpKind.Add, i));
                }
                else if (!rowHasRightType[i])
                {
                    ops.Add(new LobbyRowOp(LobbyRowOpKind.Replace, i));
                }
            }

            return ops;
        }
    }
}
