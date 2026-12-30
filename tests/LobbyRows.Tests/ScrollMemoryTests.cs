using DoW4CustomMaps;
using Xunit;

namespace LobbyRowsTests
{
    /// <summary>The position remembered when only the player is allowed to move the lobby list.</summary>
    public class WhenRememberingTheScrollPosition
    {
        [Fact]
        public void The_first_look_is_taken_as_is()
        {
            var memory = new ScrollMemory();

            Assert.Null(memory.Observe(120, 400, false, 0));
            Assert.Equal(120, memory.Saved);
        }

        [Fact]
        public void Player_scroll_is_followed_even_to_the_top()
        {
            var memory = new ScrollMemory();
            memory.Observe(240, 400, false, 0);

            Assert.Null(memory.Observe(120, 400, true, 1));
            Assert.Equal(120, memory.Saved);
            Assert.Null(memory.Observe(0, 400, true, 2));
            Assert.Equal(0, memory.Saved);
            Assert.Null(memory.Observe(0, 400, false, 3));
            Assert.Equal(0, memory.Saved);
        }

        [Fact]
        public void A_jump_to_the_top_without_player_input_is_undone_repeatedly()
        {
            var memory = new ScrollMemory();
            memory.Observe(300, 400, false, 0);

            Assert.Equal((float?)300, memory.Observe(0, 400, false, 1));
            Assert.Equal((float?)300, memory.Observe(0, 400, false, 2));
            Assert.Equal(300, memory.Saved);
        }

        [Fact]
        public void An_elastic_glide_to_the_top_is_undone_at_every_step()
        {
            var memory = new ScrollMemory();
            memory.Observe(300, 400, false, 0);
            var positions = new[] { 250f, 180f, 90f, 0f };

            for (var i = 0; i < positions.Length; i++)
            {
                Assert.Equal((float?)300, memory.Observe(positions[i], 400, false, i + 1));
                Assert.Equal(300, memory.Saved);
            }
        }

        [Fact]
        public void A_short_list_for_five_frames_holds_saved_unclamped()
        {
            var memory = new ScrollMemory();
            memory.Observe(300, 400, false, 0);

            for (var frame = 1; frame <= 5; frame++)
            {
                Assert.Equal((float?)300, memory.Observe(100, 100, false, frame));
            }

            Assert.Equal((float?)300, memory.Observe(100, 400, false, 6));
            Assert.Equal(300, memory.Saved);
        }

        [Fact]
        public void A_short_list_after_patience_targets_max_and_recovers_when_it_grows()
        {
            var memory = new ScrollMemory();
            memory.Observe(300, 400, false, 0);
            const int start = 1;

            Assert.Equal((float?)300, memory.Observe(100, 100, false, start));
            Assert.Equal((float?)100, memory.Observe(50, 100, false, start + ScrollMemory.PatienceFrames + 1));
            Assert.Equal((float?)300, memory.Observe(100, 400, false, start + ScrollMemory.PatienceFrames + 2));
            Assert.Equal(300, memory.Saved);
        }

        [Fact]
        public void A_new_short_period_gets_its_full_patience_again()
        {
            var memory = new ScrollMemory();
            memory.Observe(300, 400, false, 0);
            Assert.Equal((float?)300, memory.Observe(100, 100, false, 1));
            Assert.Null(memory.Observe(100, 100, false, 1 + ScrollMemory.PatienceFrames + 1));
            Assert.Null(memory.Observe(300, 400, false, 40));

            Assert.Equal((float?)300, memory.Observe(100, 100, false, 41));
            Assert.Equal((float?)300,
                memory.Observe(100, 100, false, 41 + ScrollMemory.PatienceFrames - 1));
            Assert.Equal(300, memory.Saved);
        }

        [Fact]
        public void Player_scroll_during_a_short_period_is_clamped_and_wins()
        {
            var memory = new ScrollMemory();
            memory.Observe(300, 400, false, 0);
            memory.Observe(100, 100, false, 1);

            Assert.Null(memory.Observe(150, 100, true, 2));
            Assert.Equal(100, memory.Saved);
            Assert.Equal((float?)100, memory.Observe(0, 100, false, 3));
        }

        [Theory]
        [InlineData(500, 400, 400)]
        [InlineData(-20, 400, 0)]
        public void Overscroll_by_the_player_is_remembered_clamped(float current, float max, float expected)
        {
            var memory = new ScrollMemory();
            memory.Observe(100, max, false, 0);

            Assert.Null(memory.Observe(current, max, true, 1));
            Assert.Equal(expected, memory.Saved);
        }

        [Fact]
        public void A_negative_max_counts_as_zero()
        {
            var memory = new ScrollMemory();

            Assert.Null(memory.Observe(50, -10, false, 0));
            Assert.Equal(0, memory.Saved);
            Assert.Null(memory.Observe(0, -10, false, 1));
            Assert.Equal(0, memory.Saved);
        }

        [Fact]
        public void Observe_may_be_called_twice_with_the_same_frame()
        {
            var memory = new ScrollMemory();
            memory.Observe(300, 400, false, 10);

            Assert.Null(memory.Observe(120, 400, true, 10));
            Assert.Equal(120, memory.Saved);
            Assert.Equal((float?)120, memory.Observe(0, 400, false, 10));
            Assert.Equal(120, memory.Saved);
        }
    }
}
