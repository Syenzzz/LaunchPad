using System.Runtime.InteropServices;
using Launchpad.Core;

namespace Launchpad.Services;

internal static class InstalledAppsProvider
{
    private static readonly Guid AppsFolderId = new("1E87508D-89C2-42F0-8A7E-645A0F50CA58");
    private static readonly Guid ShellItem2Id = new("7E9FB0D3-919F-4307-AB2E-9B1860310C93");
    private static readonly Guid EnumItemsHandlerId = new("94F60519-2850-4924-AA5A-D15E84868039");
    private static readonly Guid EnumShellItemsId = new("70629033-E363-4A28-A567-0DB78006E6D7");

    public static Task<IReadOnlyList<LaunchableApp>> LoadAsync()
    {
        var completion = new TaskCompletionSource<IReadOnlyList<LaunchableApp>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(EnumerateAppsFolder());
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "Launchpad installed apps enumeration",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static IReadOnlyList<LaunchableApp> EnumerateAppsFolder()
    {
        var folderGuid = AppsFolderId;
        var itemGuid = ShellItem2Id;
        if (SHGetKnownFolderItem(ref folderGuid, 0, IntPtr.Zero, ref itemGuid, out var appsFolder) < 0 || appsFolder is null)
        {
            return [];
        }

        var result = new List<LaunchableApp>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumShellItems? enumerator = null;
        try
        {
            var bhid = EnumItemsHandlerId;
            var riid = EnumShellItemsId;
            if (appsFolder.BindToHandler(IntPtr.Zero, ref bhid, ref riid, out enumerator) < 0 || enumerator is null)
            {
                return [];
            }

            while (enumerator.Next(1, out var item, out var fetched) == 0 && fetched == 1 && item is not null)
            {
                try
                {
                    if (item.GetDisplayName(0, out var name) < 0 || string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    if (item.GetDisplayName(0x80018001u, out var desktopParsing) < 0 || string.IsNullOrWhiteSpace(desktopParsing))
                    {
                        continue;
                    }

                    var aumid = desktopParsing.Trim();
                    var parsingName = aumid.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                        ? aumid
                        : $"shell:AppsFolder\\{aumid}";

                    if (!seen.Add(parsingName))
                    {
                        continue;
                    }

                    var id = AppIdGenerator.CreateId("manual", $"{parsingName.ToUpperInvariant()}\n\n");
                    result.Add(new LaunchableApp(id, name.Trim(), parsingName, "", ""));
                }
                finally
                {
                    Marshal.ReleaseComObject(item);
                }
            }
        }
        finally
        {
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
            Marshal.ReleaseComObject(appsFolder);
        }

        result.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
        return result;
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderItem(ref Guid rfid, uint flags, IntPtr token, ref Guid riid, out IShellItem? ppv);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig]
        int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IEnumShellItems? ppv);
        [PreserveSig]
        int GetParent(out IShellItem ppsi);
        [PreserveSig]
        int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string? ppszName);
        [PreserveSig]
        int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig]
        int Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("70629033-E363-4A28-A567-0DB78006E6D7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig]
        int Next(uint celt, out IShellItem? rgelt, out uint pceltFetched);
        [PreserveSig]
        int Skip(uint celt);
        [PreserveSig]
        int Reset();
        [PreserveSig]
        int Clone(out IEnumShellItems ppenum);
    }
}
