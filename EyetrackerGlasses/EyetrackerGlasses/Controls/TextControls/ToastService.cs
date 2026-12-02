using System;


namespace EyetrackerGlasses;

/// <summary>Показ всплывающих сообщений. ViewModel зависит только от этого интерфейса.</summary>
public interface IToastService
{
    /// <summary>Показывает сообщение и сразу возвращает управление (не ждёт скрытия).</summary>
    void Show(string message, TimeSpan? duration = null, ToastDirection? direction = null);
}

/// <summary>Реализация поверх контрола <see cref="Toast"/>, лежащего в окне.</summary>
public sealed class ToastService : IToastService
{
    private Toast? _toast;

    /// <summary>Вызывается из окна/представления: связывает сервис с контролом.</summary>
    public void Attach(Toast toast) => _toast = toast;

    public void Show(string message, TimeSpan? duration = null, ToastDirection? direction = null)
    {
        // Toast.ShowAsync сам переключается на UI-поток, поэтому Show можно вызывать из любого потока.
        // Результат не ждём: UI и ViewModel продолжают работать, пока сообщение висит.
        _ = _toast?.ShowAsync(message, duration, direction);
    }
}
