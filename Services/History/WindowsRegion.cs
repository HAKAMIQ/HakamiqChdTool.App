using Microsoft.Win32;
using System;

namespace HakamiqChdTool.App.Services;

/// <summary>Region values that Excel uses. The app sets its own culture, so they are read from Windows.</summary>
internal static class WindowsRegion
{
    public static string ListSeparator()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Control Panel\International");
            return key?.GetValue("sList") is string { Length: 1 } value ? value : ",";
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return ",";
        }
    }
}
