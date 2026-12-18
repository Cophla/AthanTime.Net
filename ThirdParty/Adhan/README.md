# Adhan calculation engine

This MIT-licensed source is the implementation shipped by the
Adhan 0.9.0 NuGet package. It is pinned to
[upstream revision 5f44be9](https://github.com/stankovski/adhan-csharp/tree/5f44be98908b133f103ab19df02868068f8f279c).
The app builds it through a project reference on Windows, macOS and Linux.

The local changes in `PrayerTimes.cs` preserve calculated whole seconds after
applying preset and user corrections and expose the duration between the
unadjusted sunrise and sunset. Keep the astronomy, presets and Qibla logic
upstream. See [LICENSE.txt](LICENSE.txt).

The unused generic time-rounding extensions and duplicate Qibla coordinate field
are omitted from this copy.
