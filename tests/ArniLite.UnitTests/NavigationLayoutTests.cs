using ArniLite.Core;
using Xunit;

namespace ArniLite.UnitTests
{
    public class NavigationLayoutTests
    {
        [Fact]
        public void DefaultWidthStaysInsideTheUsualWindowRange()
        {
            Assert.Equal(248, NavigationLayout.Clamp(0, 1180, 0));
            Assert.Equal(248, NavigationLayout.Clamp(NavigationLayout.DefaultWidth, 1180, 0));
        }

        [Theory]
        [InlineData(840, 0, 84, 420)]
        [InlineData(1180, 0, 118, 590)]
        [InlineData(1120, 340, 112, 440)]
        public void BoundsKeepTheSidebarBetweenTenAndFiftyPercent(double windowWidth, double inspectorWidth, double minWidth, double maxWidth)
        {
            NavigationLayout.GetBounds(windowWidth, inspectorWidth, out var min, out var max);
            Assert.Equal(minWidth, min, 3);
            Assert.Equal(maxWidth, max, 3);
        }

        [Fact]
        public void ClampStopsAtThePercentLimitsAndLeavesRoomForChat()
        {
            Assert.Equal(84, NavigationLayout.Clamp(40, 840, 0), 3);
            Assert.Equal(420, NavigationLayout.Clamp(900, 840, 0), 3);
            Assert.Equal(440, NavigationLayout.Clamp(560, 1120, 340), 3);
        }

        [Fact]
        public void MissingWidthFallsBackToTheDefault()
        {
            Assert.Equal(NavigationLayout.DefaultWidth, NavigationLayout.Preferred(0));
            Assert.Equal(NavigationLayout.DefaultWidth, NavigationLayout.Preferred(-12));
            Assert.Equal(300, NavigationLayout.Preferred(300));
        }
    }
}
