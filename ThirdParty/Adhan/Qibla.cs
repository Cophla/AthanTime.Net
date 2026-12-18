using Batoulapps.Adhan.Internal;

namespace Batoulapps.Adhan
{
    public class Qibla
    {
        public readonly double Direction;

        public Qibla(Coordinates coordinates)
        {
            Direction = QiblaUtil.CalculateQiblaDirection(coordinates);
        }
    }
}
