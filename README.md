# Athan Time

[English](#english) · [العربية](#arabic)

## English

Athan Time is an offline desktop app for prayer times, Athan reminders, and
Adhkar on Windows, macOS, and Linux. It works without an account and keeps
your settings on your computer.

[Download Athan Time](https://github.com/Cophla/AthanTime.Net/releases)

## What you can do

- **Follow prayer times.** See the five daily prayers, the next prayer countdown,
  the Qibla direction, and Shoroq (sunrise) as a separate time.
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

## Support

Use **Settings → General → Open logs folder** to find diagnostic files.
On Windows, the folder is usually `%APPDATA%\AthanTime\logs`.

Open **Settings → General → About** to see the app version, .NET runtime,
operating system and app architecture. Include these details when reporting a problem.

Email [athantimedotnet@gmail.com](mailto:athantimedotnet@gmail.com).

<a name="arabic"></a>
<div dir="rtl" lang="ar">
<h2>العربية — أذان تايم</h2>
<p>أذان تايم تطبيق مكتبي يعمل دون اتصال لعرض مواقيت الصلاة والتنبيه للأذان وقراءة الأذكار على ويندوز وماك ولينكس. يعمل دون حساب ويحفظ إعداداتك على جهازك.</p>
<p><a href="https://github.com/Cophla/AthanTime.Net/releases">تنزيل أذان تايم</a> · <a href="#english">English</a></p>

<h2>ماذا يمكنك أن تفعل؟</h2>
<ul>
<li><strong>تابع مواقيت الصلاة.</strong> اعرض أوقات الصلوات الخمس، والعدّ التنازلي للصلاة التالية، واتجاه القبلة، ووقت الشروق بشكل مستقل.</li>
<li><strong>اختر تنبيهاتك.</strong> اضبط تنبيهًا قبل الأذان أو عنده أو بعده. استخدم التسجيلات المرفقة أو أضف تسجيلاتك بصيغة <code dir="ltr">Ogg Vorbis</code>.</li>
<li><strong>اقرأ الأذكار دون اتصال.</strong> حدّد مواعيد يومية لأذكار الصباح والمساء والأذكار العامة من كتاب «حصن المسلم». اختر النص العربي أو معناه بإحدى لغات التطبيق السبع الأخرى. تبقى نافذة التذكير مفتوحة بحسب سرعة قراءتك، وتعرض عدًّا تنازليًا وزر «تخطّي». يمكنك إضافة أذكارك وجدولتها في قسم الأذكار الشخصية.</li>
<li><strong>استمع إلى الأذكار دون اتصال.</strong> استخدم التسجيلات المرفقة وأضف ملفاتك بصيغة <code dir="ltr">Ogg Vorbis</code> إلى قائمة التشغيل نفسها في قسم الصوت والأذكار.</li>
<li><strong>خذ استراحة للحركة.</strong> اضبط تذكيرات اختيارية للابتعاد عن الشاشة وأضف تمارينك الخاصة. <a href="docs/MOVEMENT-BREAKS.md">دليل استراحات الحركة</a></li>
<li><strong>خصّص التطبيق.</strong> اختر الوضع الفاتح أو الداكن، وشغّل التطبيق عند تسجيل الدخول، واحفظ نسخة احتياطية من إعداداتك أو استعدها من قسم «عام» في الإعدادات.</li>
</ul>
<p>يتوفر التطبيق بالعربية والإنجليزية والفرنسية والإسبانية والتركية والألمانية والإندونيسية والأردية. افتح «الإعدادات»، ثم «عام»، ثم «دليل الاستخدام» للاطّلاع على الخطوات المصوّرة دون اتصال. اضغط علامة «؟» بجوار أي إعداد لعرض شرح ومثال بلغتك.</p>

<h2>المتطلبات والتثبيت</h2>
<table>
<thead><tr><th>النظام</th><th>ما الذي تنزّله وكيف تفتحه؟</th></tr></thead>
<tbody>
<tr><td><span dir="ltr">Windows x64</span></td><td>شغّل المُثبّت، أو فك ضغط النسخة المحمولة وافتح التطبيق.</td></tr>
<tr><td>ماك 15 أو أحدث</td><td>اختر صورة القرص <code dir="ltr">DMG</code> المناسبة لمعالج <span dir="ltr">Intel</span> أو <span dir="ltr">Apple Silicon</span>، ثم اسحب <code dir="ltr">Athan Time.app</code> إلى مجلد التطبيقات، أو استخدم النسخة المحمولة.</td></tr>
<tr><td>لينكس بواجهة رسومية</td><td>اختر حزمة <code dir="ltr">DEB</code> المناسبة لمعالج <span dir="ltr">x64</span> أو <span dir="ltr">ARM64</span> على أوبونتو أو دبيان، أو فك ضغط النسخة المحمولة وشغّل <code dir="ltr">Launch-Athan-Time.sh</code>.</td></tr>
</tbody>
</table>
<p>تتضمّن التنزيلات العادية بيئة تشغيل <code dir="ltr">.NET</code>. تتطلّب الحزم التي تحمل اسم <code dir="ltr">Runtime-Not-Included</code> تثبيت بيئة التشغيل بشكل منفصل. يفتح مُثبّت ويندوز دليل التنزيل من مايكروسوفت إذا لم تكن البيئة مثبتة. إذا استخدمت ملف <code dir="ltr">ZIP</code>، فاتّبع تعليمات <code dir="ltr">INSTALL-DOTNET-RUNTIME.txt</code> المرفقة قبل فتح التطبيق.</p>
<p>لتصل إليك التذكيرات، اترك التطبيق يعمل والجهاز مستيقظًا. عند التشغيل الأول، تأكّد من المدينة المقترحة أو غيّرها. قد تختلف المواقيت المحسوبة عن جدول مسجدك المحلي. يعرض التطبيق مواقيت الصلاة بالثواني، ويحسب مدة النهار التقريبية من الشروق إلى الغروب في التاريخ المحدّد قبل تطبيق أي تعديلات على مواقيت الصلاة.</p>
<p>يكون البحث التلقائي عن التحديثات عبر <span dir="ltr">GitHub</span> مفعّلًا عند التثبيت لأول مرة، ويُفعّل مجددًا بعد الترقية. يمكنك إيقافه من قسم «عام» في الإعدادات.</p>
<p>هذا إصدار تجريبي. قد يعرض ويندوز أو ماك تحذيرًا أو يمنع تشغيل التطبيق لأن الحزم غير موقّعة. راجع <a href="packaging/README.txt">دليل التثبيت</a> لمعرفة خطوات التثبيت والتحديث والإزالة.</p>

<h2>التقنيات المستخدمة</h2>
<p>بُني التطبيق باستخدام <span dir="ltr">C# 15</span> و<span dir="ltr">.NET 11</span>، ويستخدم <span dir="ltr">Avalonia</span> لواجهة سطح المكتب و<span dir="ltr">SQLite</span> للبحث عن المدن وحفظ بيانات استراحات الحركة دون اتصال. يتطلّب البناء من الشيفرة المصدرية حزمة تطوير <span dir="ltr">.NET 11</span>. <a href="docs/PACKAGING.md">دليل البناء وإعداد الحزم</a></p>

<h2>الدعم</h2>
<p>للعثور على ملفات التشخيص، افتح «الإعدادات»، ثم «عام»، ثم «فتح مجلد السجلات». على ويندوز، يكون المجلد عادةً في <code dir="ltr">%APPDATA%\AthanTime\logs</code>.</p>
<p>لمعرفة إصدار التطبيق وبيئة تشغيل <span dir="ltr">.NET</span> ونظام التشغيل ومعمارية التطبيق، افتح «الإعدادات»، ثم «عام»، ثم «حول». أرفق هذه التفاصيل عند الإبلاغ عن مشكلة.</p>
<p>راسلنا على <a href="mailto:athantimedotnet@gmail.com" dir="ltr">athantimedotnet@gmail.com</a>.</p>
</div>
