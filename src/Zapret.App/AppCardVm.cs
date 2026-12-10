using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using Zapret.Core.Ipc;

namespace Zapret.App;

/// <summary>One card on the main screen.</summary>
public sealed class AppCardVm : INotifyPropertyChanged
{
    private static readonly double[] Tilts = { -0.6, 0.5, -0.3, 0.4, -0.5, 0.2 };
    private static Brush R(string key) => (Brush)Application.Current.FindResource(key);

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    public AppCardVm(AppDto dto, int index)
    {
        Id = dto.Id;
        ExePath = dto.ExePath;
        Tilt = Tilts[index % Tilts.Length];
        Icon = Icons.For(dto.ExePath);
        Update(dto);
    }

    public string Id { get; }
    public string ExePath { get; }
    public double Tilt { get; }
    public ImageSource? Icon { get; }
    public AppDto Dto { get; private set; } = new();

    public string Name => Dto.Name;
    public string Letter => string.IsNullOrEmpty(Dto.Name) ? "?" : Dto.Name[..1].ToUpperInvariant();
    public Visibility LetterVisibility => Icon is null ? Visibility.Visible : Visibility.Collapsed;
    public bool Blocked => Dto.EffectivelyBlocked;
    public bool TemporarilyAllowed => Dto.Blocked && !Dto.EffectivelyBlocked && Dto.AllowUntilUtc is not null;

    public Brush CardBg => Blocked ? R("CardBlocked") : R("CardPaper");
    public Brush ButtonBg => Blocked ? R("Red") : R("Green");
    public string ButtonText => Blocked ? "Интернет нельзя" : "Интернет можно";
    public string ButtonHint => Blocked ? "Нажми, чтобы разрешить интернет" : "Нажми, чтобы запретить интернет";
    public Geometry LockGeometry => (Geometry)Application.Current.FindResource(Blocked ? "LockClosed" : "LockOpen");
    public Brush StatusBrush => Blocked ? R("Red") : R("Green");

    public string Status
    {
        get
        {
            if (TemporarilyAllowed)
                return $"Отпущен погулять до {Dto.AllowUntilUtc!.Value.ToLocalTime():HH:mm}, потом снова нельзя";
            if (!Blocked) return "Интернет можно";
            var n = Dto.BlockedAttempts;
            var s = $"Сидит без интернета · барсук отогнал {n.ToString("N0", Ru.Culture)} {Ru.Plural(n, "попытку", "попытки", "попыток")}";
            if (Dto.HelperCount > 0)
                s += $" · и ещё {Dto.HelperCount} {Ru.Plural(Dto.HelperCount, "помощник", "помощника", "помощников")} тоже";
            return s;
        }
    }

    public string Warning => Dto.SystemHelpersSeen.Count == 0
        ? ""
        : $"Программа запускала {string.Join(", ", Dto.SystemHelpersSeen.Take(3))}. Через такие общие помощники Windows интернет может проскочить, полная изоляция будет в следующей версии.";

    public Visibility WarningVisibility => Dto.SystemHelpersSeen.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

    public string AllowText => TemporarilyAllowed ? "Вернуть запрет сейчас" : "Пустить на 10 минут";
    public Visibility AllowVisibility => Dto.Blocked ? Visibility.Visible : Visibility.Collapsed;

    public void Update(AppDto dto)
    {
        Dto = dto;
        Raise(string.Empty); // everything may have changed
    }
}
