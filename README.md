# Athan Time

[English](#english) · [العربية](#arabic)

## English

Athan Time is an offline desktop app for prayer times, Athan reminders, and
Adhkar on Windows, macOS, and Linux. It works without an account and keeps
your settings on your computer.

[Download Athan Time](https://github.com/Cophla/AthanTime.Net/releases)

## What you can do

- **Follow prayer times.** See the five daily prayers, the next prayer countdown,
  and Shoroq (sunrise) as a separate time.
- **Choose your reminders.** Set alerts before, at, or after Athan. Use the
  included recordings or your own Ogg Vorbis audio.
- **Read Adhkar offline.** Set daily schedules for morning, evening, and general
  Adhkar from *Hisnul Muslim*. Choose the original Arabic or a meaning in
  one of the other seven app languages. Reminders stay open for your
  reading pace and show a countdown with a **Skip** button. Add and schedule your
  own readings from the Personalized Adhkar panel.
- **Listen to Adhkar offline.** Use built-in recordings and add your own Ogg
  Vorbis files to the same playlist under Audio & Adhkar.
- **Take movement breaks.** Set optional reminders to step away from the screen
  and add your own ideas. [Movement break guide](docs/MOVEMENT-BREAKS.md)
- **Make it yours.** Choose light or dark mode, start the app at sign-in, and
  back up or restore your settings from **Settings → General**.

Available in English, Arabic, French, Spanish, Turkish, German, Indonesian, and Urdu.
Open **Settings → General → User guide** for illustrated offline instructions,
or use **?** next to a setting for an explanation and example in your language.

## Requirements and setup

| System | What to download and open |
| --- | --- |
| Windows x64 | Run the Setup file, or extract the Portable ZIP and open the app. |
| macOS 15 or later | Choose the Intel or Apple Silicon DMG and drag **Athan Time.app** into Applications, or use the portable ZIP. |
| Linux desktop | Choose the x64 or ARM64 DEB on Ubuntu or Debian, or extract the portable ZIP and run **Launch-Athan-Time.sh**. |

Regular downloads include .NET. Downloads labeled **Runtime-Not-Included**
require a separate .NET installation. Windows Setup opens Microsoft's
download guide if .NET is missing. For a ZIP, follow the included
**INSTALL-DOTNET-RUNTIME.txt** before opening the app.

Keep the app running and your computer awake to receive reminders. On first launch,
confirm or change the suggested city.
Calculated prayer times may differ from your local mosque's timetable.
Prayer times display seconds. Estimated daylight shows the time between
sunrise and sunset for the selected date, before any prayer-time offsets.

Automatic GitHub update checks are on for new installs and turn back on after
an upgrade. Turn them off in **Settings → General**.

This is a beta. Windows and macOS may warn or block launch because the
downloads are unsigned. See the [installation guide](packaging/README.txt)
for setup, updates, and removal.

## Technology

Built with C# 15, .NET 11, Avalonia for the desktop interface, and SQLite
for offline city search and movement-break data. Building from source
requires the .NET 11 SDK. [Build and packaging guide](docs/PACKAGING.md)

## Support and project links

Use **Settings → General → Open logs folder** to find diagnostic files.
On Windows, the folder is usually `%APPDATA%\AthanTime\logs`.

Open **Settings → General → About** to see the app version, .NET runtime,
operating system and app architecture. Include these details when reporting a problem.

- Email [athantimedotnet@gmail.com](mailto:athantimedotnet@gmail.com).
- [Product requirements](docs/REQUIREMENTS.md)
- [Developer and AI-agent guide](AGENTS.md)
- [Third-party notices and credits](THIRD-PARTY-NOTICES.md)

<a name="arabic"></a>
<div dir="rtl" lang="ar">
<h2>العربية — أذان تايم</h2>
<p>أذان تايم تطبيق مكتبي لمواقيت الصلاة والأذان والأذكار على ويندوز وماك ولينكس. يعمل دون اتصال أو حساب، ويحفظ إعداداتك على جهازك.</p>
<p><a href="https://github.com/Cophla/AthanTime.Net/releases">تنزيل أذان تايم</a> · <a href="#english">English</a></p>

<h3>ماذا يمكنك أن تفعل؟</h3>
<ul>
<li><strong>تابع مواقيت الصلاة.</strong> اعرض الصلوات الخمس ووقت الشروق واتجاه القبلة والعدّ التنازلي للصلاة التالية.</li>
<li><strong>اضبط التنبيهات كما يناسبك.</strong> اختر تنبيهًا قبل الصلاة أو عند حلول وقتها أو بعده. استخدم تسجيلًا مرفقًا أو أضف تسجيلك الخاص.</li>
<li><strong>اقرأ الأذكار واستمع إليها.</strong> اضبط مواعيد أذكار الصباح والمساء والأذكار العامة، وأضف أذكارك الشخصية. يمكنك اختيار لغة القراءة وترتيب تشغيل التسجيلات.</li>
<li><strong>خذ استراحة للحركة.</strong> حدّد توقيت التذكيرات ولغتها، واكتب إرشاداتك الخاصة إن أردت.</li>
<li><strong>خصّص التطبيق.</strong> اختر الوضع الفاتح أو الداكن، وفعّل التشغيل عند تسجيل الدخول، واحفظ نسخة احتياطية من إعداداتك.</li>
</ul>
<p>يتوفر التطبيق بثماني لغات. افتح «الإعدادات»، ثم «عام»، ثم «دليل الاستخدام» للخطوات المصوّرة. اضغط علامة الاستفهام بجوار أي إعداد للاطّلاع على شرح ومثال.</p>

<h3>كيف تثبّت التطبيق؟</h3>
<ul>
<li><strong>ويندوز:</strong> اختر مُثبّت <code dir="ltr">Windows x64</code> أو فك ضغط النسخة المحمولة وشغّل التطبيق.</li>
<li><strong>ماك 15 أو أحدث:</strong> اختر إصدار معالجك، سواء كان <code dir="ltr">Intel</code> أو <code dir="ltr">Apple Silicon</code>. افتح صورة القرص واسحب التطبيق إلى مجلد التطبيقات، أو استخدم النسخة المحمولة.</li>
<li><strong>لينكس:</strong> اختر حزمة <code dir="ltr">DEB</code> المناسبة لمعالجك إذا كنت تستخدم أوبونتو أو دبيان. لاستخدام النسخة المحمولة، فك الضغط وشغّل <code dir="ltr">Launch-Athan-Time.sh</code>.</li>
</ul>
<p>تتضمّن التنزيلات العادية بيئة التشغيل. إذا اخترت حزمة تحمل اسم <code dir="ltr">Runtime-Not-Included</code>، اتّبع التعليمات المرفقة لتثبيت <code dir="ltr">.NET 11</code>.</p>
<p>في أول تشغيل، تأكّد من المدينة المقترحة أو غيّرها. لتصل إليك التذكيرات، اترك التطبيق يعمل والجهاز مستيقظًا. قد تختلف المواقيت المحسوبة عن جدول مسجدك المحلي.</p>
<p>هذا إصدار تجريبي. قد يعرض ويندوز أو ماك تحذيرًا عند تشغيل التنزيلات غير الموقّعة. راجع <a href="packaging/README.txt">دليل التثبيت</a> عند الحاجة.</p>

<h3>الدعم</h3>
<p>لمعرفة إصدار التطبيق ومعلومات النظام، افتح «الإعدادات»، ثم «عام»، ثم «حول». راسلنا على <a href="mailto:athantimedotnet@gmail.com" dir="ltr">athantimedotnet@gmail.com</a>.</p>
</div>
