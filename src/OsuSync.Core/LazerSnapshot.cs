using System.Reflection;
using osu.Game.Database;
using Realms;

namespace OsuSync.Core;

public class SchemaMismatchException(ulong file, ulong supported) : Exception(
    file > supported
        ? L.T($"lazer 更新後資料庫版本變成 {file}（osu-sync 只支援 {supported}），為避免損壞資料已停止同步。請更新 osu-sync。", $"lazer 更新后数据库版本变成 {file}（osu-sync 只支持 {supported}），为避免损坏数据已停止同步。请更新 osu-sync。", $"lazer was updated and its database is now version {file} (osu-sync supports {supported}). Sync has stopped to keep your data safe. Please update osu-sync.")
        : L.T($"lazer 的資料庫版本 {file} 比 osu-sync 支援的 {supported} 舊，為避免損壞資料已停止同步。請更新 lazer。", $"lazer 的数据库版本 {file} 比 osu-sync 支持的 {supported} 旧，为避免损坏数据已停止同步。请更新 lazer。", $"lazer's database version {file} is older than the {supported} osu-sync supports. Sync has stopped to keep your data safe. Please update lazer."))
{
    public ulong File = file, Supported = supported;
}

/// <summary>
/// Read-only view of lazer's client.realm through a copy, so the live file (possibly in use by lazer) is never opened by us.
/// Never use RealmAccess for reading: its constructor purges pending deletions and cleans the file store.
/// </summary>
public sealed class LazerSnapshot : IDisposable
{
    public readonly Realm Realm;
    readonly string lazerDir;

    public static readonly ulong SupportedSchema = Convert.ToUInt64(
        typeof(RealmAccess).GetField("schema_version", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));

    LazerSnapshot(string lazerDir, Realm realm) => (this.lazerDir, Realm) = (lazerDir, realm);

    public string FilePath(string hash) => BlobPath(lazerDir, hash);

    /// <summary>lazer stores every file once, named by its SHA256: files/a/ab/abcd…</summary>
    public static string BlobPath(string lazerDir, string hash) => Path.Combine(lazerDir, "files", hash[..1], hash[..2], hash);

    public static LazerSnapshot Open(string lazerDir, string cacheDir)
    {
        string src = Path.Combine(lazerDir, "client.realm");
        string dir = Path.Combine(cacheDir, "lazer-snapshot");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        string dst = Path.Combine(dir, "client.realm");

        // lazer may write while we copy; retry until the file didn't change during the copy.
        for (int attempt = 0; ; attempt++)
        {
            var before = new FileInfo(src);
            (long len, DateTime mtime) = (before.Length, before.LastWriteTimeUtc);
            File.Copy(src, dst, true);
            var after = new FileInfo(src);
            if (after.Length == len && after.LastWriteTimeUtc == mtime) break;
            if (attempt == 4) throw new IOException(L.T("client.realm 持續變動中，稍後再試", "client.realm 持续变动中，稍后再试", "client.realm keeps changing, will try again later"));
            Thread.Sleep(1000);
        }

        ulong fileSchema = ReadSchemaVersion(dst);
        if (fileSchema != SupportedSchema) throw new SchemaMismatchException(fileSchema, SupportedSchema);

        var realm = Realm.GetInstance(new RealmConfiguration(dst) { IsReadOnly = true, SchemaVersion = SupportedSchema });
        return new LazerSnapshot(lazerDir, realm);
    }

    /// <summary>Schema version stored in a realm file, read without migrating it. Realm only exposes this internally.</summary>
    public static ulong ReadSchemaVersion(string realmPath)
    {
        using var r = Realm.GetInstance(new RealmConfiguration(realmPath) { IsReadOnly = true, IsDynamic = true });
        object handle = typeof(Realm).GetMembers(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                                     .Select(m => m switch
                                     {
                                         FieldInfo f when f.FieldType.Name == "SharedRealmHandle" => f.GetValue(r),
                                         PropertyInfo p when p.PropertyType.Name == "SharedRealmHandle" => p.GetValue(r),
                                         _ => null
                                     }).First(x => x != null)!;
        return (ulong)handle.GetType().GetMethod("GetSchemaVersion")!.Invoke(handle, null)!;
    }

    public void Dispose() => Realm.Dispose();
}
