using System.IO;

namespace SkadiAdmin;

/// <summary>
/// Авторизация учителя по файлу-ключу на флешке:
/// если на любом съёмном диске есть файл с заданным именем — доступ как по мастер-паролю.
/// </summary>
public static class UsbKeyAuth
{
    public const string KeyFileName = "skadi_teacher.key";

    public static bool IsKeyPresent()
    {
        try
        {
            return DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Removable && d.IsReady)
                .Any(d => File.Exists(Path.Combine(d.RootDirectory.FullName, KeyFileName)));
        }
        catch (Exception ex)
        {
            Log.Error("Ошибка проверки флешки-ключа", ex);
            return false;
        }
    }
}
