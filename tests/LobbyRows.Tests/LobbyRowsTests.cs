using System.Collections.Generic;
using DoW4CustomMaps;
using Xunit;

namespace LobbyRowsTests
{
    /// <summary>Which maps are taken over, and how many rows they get.</summary>
    public class WhenChoosingTheRows
    {
        [Theory]
        [InlineData(false, 8, true)]
        [InlineData(false, 6, false)]
        [InlineData(false, 4, false)]
        [InlineData(true, 8, false)]
        public void OnlyOutsideTLS_and_with_more_slots_than_the_game_shows(bool isTls, int visibleSlots, bool expected)
        {
            Assert.Equal(expected, LobbyRows.ShouldTakeOver(isTls, visibleSlots));
        }

        [Theory]
        [InlineData(7, 9)]
        [InlineData(8, 10)]
        [InlineData(11, 12)]
        [InlineData(12, 12)]
        [InlineData(20, 12)]
        public void The_row_count_is_the_slots_plus_the_blank_rows_clamped_to_the_range(int visibleSlots, int expected)
        {
            Assert.Equal(expected, LobbyRows.TargetRows(visibleSlots));
        }

        [Theory]
        [InlineData(0, 8, true)]
        [InlineData(7, 8, true)]
        [InlineData(8, 8, false)]
        [InlineData(9, 8, false)]
        public void Only_the_rows_below_the_slot_count_are_player_rows(int index, int visibleSlots, bool expected)
        {
            Assert.Equal(expected, LobbyRows.IsPlayerRow(index, visibleSlots));
        }

        [Fact]
        public void The_game_keeps_six_rows_outside_TLS()
        {
            Assert.Equal(6, LobbyRows.GameRows);
        }
    }

    /// <summary>When the players panel is kept open for a row menu.</summary>
    public class WhenAMenuIsOpen
    {
        [Theory]
        [InlineData(8, true, true)]
        [InlineData(8, false, false)]
        [InlineData(6, true, false)]
        [InlineData(12, true, true)]
        public void Only_rows_past_the_sixth_get_the_panel_kept_open(int rowCount, bool anyMenuOpen, bool expected)
        {
            Assert.Equal(expected, LobbyRows.KeepPanelOpen(rowCount, anyMenuOpen));
        }
    }

    /// <summary>The steps a refresh takes.</summary>
    public class WhenPlanningTheRows
    {
        [Fact]
        public void A_full_list_of_eight_correct_rows_is_left_alone()
        {
            // The regression: rows 7 and 8 used to be rebuilt on every refresh.
            Assert.Empty(LobbyRows.Plan(new List<bool> { true, true, true, true, true, true, true, true }, 8));
        }

        [Fact]
        public void Missing_rows_are_added_at_the_end()
        {
            Assert.Equal(new[] { Add(6), Add(7) }, LobbyRows.Plan(new List<bool>
            {
                true, true, true, true, true, true,
            }, 8));
        }

        [Fact]
        public void Too_many_rows_are_trimmed_from_the_end_downwards()
        {
            Assert.Equal(new[] { RemoveAt(9), RemoveAt(8) }, LobbyRows.Plan(new List<bool>
            {
                true, true, true, true, true, true, true, true, true, true,
            }, 8));
        }

        [Fact]
        public void Ten_rows_that_are_all_right_are_left_alone()
        {
            // Eight player rows plus the two blank rows.
            Assert.Empty(LobbyRows.Plan(new List<bool>
            {
                true, true, true, true, true, true, true, true, true, true,
            }, 10));
        }

        [Fact]
        public void A_row_of_the_wrong_kind_is_replaced_in_place()
        {
            Assert.Equal(new[] { Replace(3) }, LobbyRows.Plan(new List<bool>
            {
                true, true, true, false, true, true, true, true,
            }, 8));
        }

        [Fact]
        public void An_empty_list_gets_one_row_per_slot()
        {
            var expected = new List<LobbyRowOp>();
            for (var i = 0; i < 8; i++)
            {
                expected.Add(Add(i));
            }

            Assert.Equal(expected, LobbyRows.Plan(new List<bool>(), 8));
        }

        [Fact]
        public void The_list_is_trimmed_before_a_row_is_replaced()
        {
            Assert.Equal(new[] { RemoveAt(8), Replace(2) }, LobbyRows.Plan(new List<bool>
            {
                true, true, false, true, true, true, true, true, true,
            }, 8));
        }

        static LobbyRowOp Add(int index)
        {
            return new LobbyRowOp(LobbyRowOpKind.Add, index);
        }

        static LobbyRowOp RemoveAt(int index)
        {
            return new LobbyRowOp(LobbyRowOpKind.RemoveAt, index);
        }

        static LobbyRowOp Replace(int index)
        {
            return new LobbyRowOp(LobbyRowOpKind.Replace, index);
        }
    }
}
