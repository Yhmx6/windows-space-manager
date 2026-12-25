using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using Windows.Management.Deployment;

namespace SpaceManager
{
    internal sealed class RegisteredPackage
    {
        internal string Location = "", Family = "", FullName = "", Title = "", Role = "应用包";
        internal bool IsFramework => Role == "应用框架";
        internal bool BelongsTo(string scope) =>
            Ntfs.Under(Location, scope) && !string.IsNullOrWhiteSpace(Family) && FullName.Length > 0 &&
            Info.CI.Equals(Path.GetFileName(Location), FullName) &&
            Info.CI.Equals(Path.GetFileName(Path.GetDirectoryName(Location)), "WindowsApps");

        internal FileFact Inspect(Volume volume, string scope)
        {
            if (!BelongsTo(scope) || !Ntfs.Same(Location, Ntfs.Normalize(Location)) ||
                !Ntfs.SafeParents(Location, out _) || Ntfs.VolumeAt(Location).Id != volume.Id)
                throw new IOException("登记位置所在卷、路径或属性不符。");
            using var h = Ntfs.Open(Location);
            var f = Ntfs.Fact(h,Location);
            if (!f.Folder || !Ntfs.Same(Ntfs.FinalName(h),Location)) throw new IOException("应用包实际位置已变化。");
            return f;
        }
    }

    internal sealed class PackageCatalog
    {
        internal readonly List<RegisteredPackage> Entries = new List<RegisteredPackage>();
        internal int Unavailable;
        internal bool Complete = true;
        // 部分资源包没有可本地化的显示名称。WinRT 会将 ERROR_NOT_FOUND 投影为普通 Exception。
        internal static bool OptionalField(Exception ex) => Discovery.Recoverable(ex) ||
            ex.GetType() == typeof(Exception) && ex.HResult < 0;
        internal static PackageCatalog Current(CancellationToken token, string family = null)
        {
            var result = new PackageCatalog();
            try
            {
                var manager = new PackageManager();
                const PackageTypes types = PackageTypes.Main | PackageTypes.Framework | PackageTypes.Resource;
                var registered = family == null ? manager.FindPackagesForUserWithPackageTypes("", types) :
                    manager.FindPackagesForUserWithPackageTypes("", family, types);
                foreach (var package in registered)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (package.IsBundle) continue;
                        string location = Ntfs.Normalize(package.InstalledLocation?.Path);
                        if (location == "") { result.Unavailable++; result.Complete = false; continue; }
                        if (!Kind.Is(Path.GetFileName(Path.GetDirectoryName(location)), "WindowsApps")) continue;
                        var id = package.Id;
                        if (family != null && !Kind.Is(family, id.FamilyName)) continue;
                        string label = "";
                        try { if(!package.IsResourcePackage && !package.IsFramework)label = Info.Clean(package.DisplayName); }
                        catch (Exception ex) when (OptionalField(ex)) { }
                        if (label.Length == 0 || label.StartsWith("ms-resource:",StringComparison.OrdinalIgnoreCase)) label = id.Name;
                        var row = new RegisteredPackage
                        {
                            Location = location, Family = id.FamilyName, FullName = id.FullName, Title = label,
                            Role = package.IsFramework ? "应用框架" : package.IsResourcePackage ? "应用资源包" : "应用包"
                        };
                        if (row.BelongsTo(Ntfs.Root(location))) result.Entries.Add(row);
                        else { result.Unavailable++; result.Complete = false; }
                    }
                    catch (Exception ex) when (OptionalField(ex))
                    {
                        result.Unavailable++;
                        result.Complete = false;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result.Complete = false;
                result.Unavailable++;
            }
            return result;
        }
    }
}
