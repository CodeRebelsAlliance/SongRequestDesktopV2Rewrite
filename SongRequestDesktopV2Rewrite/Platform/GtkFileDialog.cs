using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace SongRequestDesktopV2Rewrite;

/// <summary>
/// Native GTK 3 open-file dialog for Linux.
///
/// Photino's bundled Linux dialog joins every allowed extension into one
/// semicolon-separated string and then passes that whole string to a single
/// <c>gtk_file_filter_add_pattern()</c> call (<c>"*.mp3;*.wav;*.flac"</c>).
/// GTK treats that as one literal glob, so nothing matches and the chooser only
/// shows folders. Showing the dialog ourselves lets each extension be added as
/// its own pattern.
/// </summary>
internal static class GtkFileDialog
{
    public static bool IsSupported => OperatingSystem.IsLinux();

    private const int GtkFileChooserActionOpen = 0;
    private const int GtkResponseCancel = -6;
    private const int GtkResponseAccept = -3;

    public static string[]? ShowOpenFile(
        string title,
        string? defaultPath,
        bool multiSelect,
        string? filterName,
        IEnumerable<string>? extensions)
    {
        if (!IsSupported) return null;

        var dialog = IntPtr.Zero;
        FileActivatedHandler? onFileActivated = null;
        try
        {
            dialog = gtk_dialog_new();
            if (dialog == IntPtr.Zero) return null;

            gtk_window_set_title(dialog, string.IsNullOrWhiteSpace(title) ? "Choose file" : title);
            gtk_window_set_modal(dialog, 1);
            gtk_window_set_default_size(dialog, 900, 600);
            gtk_dialog_add_button(dialog, "_Cancel", GtkResponseCancel);
            gtk_dialog_add_button(dialog, "_Open", GtkResponseAccept);
            gtk_dialog_set_default_response(dialog, GtkResponseAccept);

            var chooser = gtk_file_chooser_widget_new(GtkFileChooserActionOpen);
            if (chooser == IntPtr.Zero) return null;

            gtk_box_pack_start(gtk_dialog_get_content_area(dialog), chooser, 1, 1, 0);

            var folder = !string.IsNullOrWhiteSpace(defaultPath)
                ? defaultPath!
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (!string.IsNullOrWhiteSpace(folder))
                gtk_file_chooser_set_current_folder(chooser, folder);

            gtk_file_chooser_set_select_multiple(chooser, multiSelect ? 1 : 0);

            var patterns = BuildFilterPatterns(extensions);
            if (patterns.Length > 0)
            {
                var filter = gtk_file_filter_new();
                if (filter != IntPtr.Zero)
                {
                    gtk_file_filter_set_name(filter, string.IsNullOrWhiteSpace(filterName) ? "Files" : filterName);
                    foreach (var pattern in patterns)
                        gtk_file_filter_add_pattern(filter, pattern);
                    gtk_file_chooser_add_filter(chooser, filter);
                    g_object_unref(filter);
                }
            }

            var allFilter = gtk_file_filter_new();
            if (allFilter != IntPtr.Zero)
            {
                gtk_file_filter_set_name(allFilter, "All files");
                gtk_file_filter_add_pattern(allFilter, "*");
                gtk_file_chooser_add_filter(chooser, allFilter);
                g_object_unref(allFilter);
            }

            // Without GtkFileChooserDialog's wiring, double-clicking a row only emits
            // "file-activated"; make that accept the selection like the Open button.
            onFileActivated = (_, _) => gtk_dialog_response(dialog, GtkResponseAccept);
            g_signal_connect_data(
                chooser,
                "file-activated",
                Marshal.GetFunctionPointerForDelegate(onFileActivated),
                IntPtr.Zero,
                IntPtr.Zero,
                0);

            gtk_widget_show_all(dialog);

            var response = gtk_dialog_run(dialog);
            if (response != GtkResponseAccept) return Array.Empty<string>();

            if (!multiSelect)
            {
                var filename = gtk_file_chooser_get_filename(chooser);
                if (filename == IntPtr.Zero) return Array.Empty<string>();
                try
                {
                    var path = Marshal.PtrToStringUTF8(filename);
                    return string.IsNullOrEmpty(path) ? Array.Empty<string>() : new[] { path! };
                }
                finally
                {
                    g_free(filename);
                }
            }

            var list = gtk_file_chooser_get_filenames(chooser);
            if (list == IntPtr.Zero) return Array.Empty<string>();
            try
            {
                var results = new List<string>();
                for (var node = list; node != IntPtr.Zero; node = Marshal.ReadIntPtr(node, IntPtr.Size))
                {
                    var data = Marshal.ReadIntPtr(node);
                    if (data == IntPtr.Zero) continue;
                    var path = Marshal.PtrToStringUTF8(data);
                    if (!string.IsNullOrEmpty(path)) results.Add(path!);
                    g_free(data);
                }
                return results.ToArray();
            }
            finally
            {
                g_slist_free(list);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            GC.KeepAlive(onFileActivated);
            if (dialog != IntPtr.Zero)
            {
                try { gtk_widget_destroy(dialog); } catch { }
            }
        }
    }

    /// <summary>
    /// Turns bare extension names ("mp3", "*.wav") into the individual GTK
    /// patterns the filter needs ("*.mp3", "*.wav").
    /// </summary>
    internal static string[] BuildFilterPatterns(IEnumerable<string>? extensions)
    {
        if (extensions == null) return Array.Empty<string>();

        return extensions
            .Select(ext => (ext ?? string.Empty).Trim().TrimStart('*').TrimStart('.'))
            .Where(ext => ext.Length > 0 && ext.IndexOfAny(new[] { '*', '?', '/', ';', '|' }) < 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(ext => "*." + ext)
            .ToArray();
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FileActivatedHandler(IntPtr chooser, IntPtr userData);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr gtk_dialog_new();

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl, EntryPoint = "gtk_window_set_title")]
    private static extern void gtk_window_set_title(
        IntPtr window,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string title);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void gtk_window_set_modal(IntPtr window, int modal);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void gtk_window_set_default_size(IntPtr window, int width, int height);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr gtk_dialog_add_button(
        IntPtr dialog,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string buttonText,
        int responseId);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void gtk_dialog_set_default_response(IntPtr dialog, int responseId);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void gtk_dialog_response(IntPtr dialog, int responseId);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr gtk_dialog_get_content_area(IntPtr dialog);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr gtk_file_chooser_widget_new(int action);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void gtk_box_pack_start(IntPtr box, IntPtr child, int expand, int fill, uint padding);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void gtk_widget_show_all(IntPtr widget);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int gtk_dialog_run(IntPtr dialog);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void gtk_widget_destroy(IntPtr widget);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int gtk_file_chooser_set_current_folder(
        IntPtr chooser,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string folder);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void gtk_file_chooser_set_select_multiple(IntPtr chooser, int selectMultiple);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr gtk_file_chooser_get_filename(IntPtr chooser);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr gtk_file_chooser_get_filenames(IntPtr chooser);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void gtk_file_chooser_add_filter(IntPtr chooser, IntPtr filter);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr gtk_file_filter_new();

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void gtk_file_filter_set_name(
        IntPtr filter,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport("libgtk-3.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void gtk_file_filter_add_pattern(
        IntPtr filter,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pattern);

    [DllImport("libgobject-2.0.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void g_object_unref(IntPtr obj);

    [DllImport("libgobject-2.0.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern ulong g_signal_connect_data(
        IntPtr instance,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string detailedSignal,
        IntPtr handler,
        IntPtr data,
        IntPtr destroyData,
        int connectFlags);

    [DllImport("libglib-2.0.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void g_free(IntPtr memory);

    [DllImport("libglib-2.0.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern void g_slist_free(IntPtr list);
}
