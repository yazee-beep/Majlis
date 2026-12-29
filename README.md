# مجلس · Majlis

<p dir="rtl">
مجلس لانشر ألعاب خفيف لويندوز، من تطوير عربي. يجمع ألعابك في مكان واحد: ستيم، إيبك، إكس بوكس، رايوت، روكستار، EA، يوبيسوفت، والألعاب اللي على أقراصك، وأي لانشر تضيفه بنفسك.
</p>

[English below](#english)

<div dir="rtl">

## وش يسوي

- **كل ألعابك في مكان واحد:** يقرأ اللانشرات المثبتة، ويدوّر على مجلدات الألعاب في كل الأقراص.
- **ألعاب ستيم غير المثبتة:** يعرض الألعاب اللي لعبتها بحسابك وما هي على الجهاز. تضغط «نزّل» ويبدأ ستيم التنزيل، وتحذف المثبتة من «احذف من الجهاز».
- **تبديل حساب ستيم:** يعرض حساباتك بصورها وأسمائها، وتختار واحد بضغطة.
- **لانشرات من عندك:** تضيف مجلد فيه اختصارات ألعاب، أو برنامج زي المحاكيات.
- **إصلاح الاختصارات:** إذا نقلت لعبة لمكان ثاني، يصلّح اختصارها.
- **ثيمات ولغتين:** فاتح وداكن وثيمات ثانية، بالعربي أو الإنجليزي.
- **يشتغل في الخلفية:** يجلس جنب الساعة، ويشتغل مع ويندوز إذا تبي.

## التثبيت

1. نزّل آخر نسخة من [Releases](../../releases) وفكّ الملف في أي مجلد.
2. شغّل `Majlis.exe`.

يحتاج ويندوز 10 أو 11 (64 بت)، و[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)، وMicrosoft Edge WebView2، وهو موجود أصلًا في ويندوز 11.

## الخصوصية

مجلس ما يفتح ملفاتك ولا يقرأ محتواها. كل اللي يقرأه أسماء المجلدات والاختصارات وسجلات اللانشرات، عشان يعرف وين ألعابك. وكل بياناتك تبقى على جهازك، وما فيه حسابات ولا تتبّع. ما فيه أي ذكاء اصطناعي، ولا يرسل بياناتك لأي جهة. يتصل بس بموقعين، وكلهم تبع ستيم: متجر ستيم (`api.steampowered.com`)، يرسل له أرقام الألعاب بس عشان يجيب أسماءها، وسيرفر صور ستيم عشان أغلفة الألعاب. والكود كله مفتوح، وتقدر تتأكد بنفسك.

</div>

---

<a id="english"></a>

## English

Majlis is a light game launcher for Windows, made by an Arab developer. It puts the games from Steam, Epic Games, Xbox, Riot, Rockstar, EA and Ubisoft, the game folders on your drives, and any launcher you add yourself, in one place. The interface is in Arabic or English.

### Features

- **One library:** reads the launchers you have installed and finds game folders on every drive.
- **Steam games that are not installed:** lists the games your Steam account has played that are not on this PC. **Install** asks Steam to download one; **Remove from PC** uninstalls it. Steam closes for a few seconds and comes back on the same account.
- **Switch Steam account:** pick one of the accounts saved in Steam, shown with its picture and name.
- **Your own launchers:** add a folder of game shortcuts, or a program such as an emulator.
- **Shortcut repair:** when a game moves, its shortcut is fixed.
- **Themes, two languages, tray icon, start with Windows.**

Install and remove work for Steam only. For the other launchers, Majlis shows installed games and opens the launcher itself.

### Install

1. Download the latest zip from [Releases](../../releases) and extract it to any folder.
2. Run `Majlis.exe`.

You need Windows 10 or 11 (64-bit), the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0), and the Microsoft Edge WebView2 Runtime, which Windows 11 already includes.

### Build

```powershell
dotnet publish src\Majlis\Majlis.csproj -c Release -r win-x64 --self-contained false -o publish
```

Tests:

```powershell
dotnet run --project tests\Majlis.Tests
```

```powershell
powershell -File tools\e2e.ps1
```

`tools\e2e.ps1` needs a Debug build, and any running copy of Majlis must be closed first.

The app is C# on .NET 10 (WinForms). Its interface is HTML, CSS and JavaScript in `src/Majlis/wwwroot`, shown through WebView2.

### Privacy

Majlis does not open or read your personal files. To find games it looks only at folder and shortcut names and at the launchers' own records. Your library, settings and pictures stay on your PC, with no account and no tracking. There is no AI in Majlis and it sends your data nowhere. It talks to two Steam services only: Steam's public store service (`api.steampowered.com`), which gets app ids and nothing else so it can return game names, and Steam's image server, for game covers. All the code is here for anyone to check.

### License

[MIT](LICENSE) © 2026 Yazeed
