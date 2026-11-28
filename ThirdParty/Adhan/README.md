# Adhan calculation engine

This MIT-licensed source is the implementation shipped by the
Adhan 0.9.0 NuGet package. It is pinned to
[upstream revision 5f44be9](https://github.com/stankovski/adhan-csharp/tree/5f44be98908b133f103ab19df02868068f8f279c).
The app builds it through a project reference on Windows, macOS and Linux.

The only local algorithm change is the final minute rounding in
`internal/CalendarUtil.cs`. Any remaining fraction advances to the next
whole UTC minute, after Adhan applies the preset and user corrections.
Keep the astronomy, presets and Qibla logic upstream. See [LICENSE.txt](LICENSE.txt).
