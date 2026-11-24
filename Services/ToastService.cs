namespace BookCraft.Services;

public record Toast(string Title, string Message, string Icon, Guid Id);

/// <summary>Minecraft-style "Achievement Get!" pop-ups.</summary>
public class ToastService
{
    public event Action<Toast>? OnShow;

    public void Achievement(string message, string icon = "star") =>
        OnShow?.Invoke(new Toast("Achievement Get!", message, icon, Guid.NewGuid()));

    public void Info(string message, string icon = "book") =>
        OnShow?.Invoke(new Toast("Notice", message, icon, Guid.NewGuid()));

    public void Error(string message) =>
        OnShow?.Invoke(new Toast("Uh oh!", message, "heart", Guid.NewGuid()));
}
