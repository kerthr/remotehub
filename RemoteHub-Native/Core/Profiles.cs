namespace RemoteHub.Core;

/// <summary>
/// Shared authentication profiles (login + password/key applied to any session, like Xshell's credential
/// profiles) and their optional mirroring to Bitwarden.
///
/// Storage modes (Settings.ProfileStorage):
///   "pc"   — passwords on this PC only (DPAPI). Default. No Bitwarden.
///   "both" — on the PC and mirrored to Bitwarden.
///   "bw"   — only in Bitwarden; the PC keeps no password, it is fetched at connect time.
/// Sync modes (Settings.ProfileSync): "off", "manual", "auto" (push/pull after every change and on unlock).
///
/// In Bitwarden a profile is a login item inside the RemoteHub folder: name = profile name, username =
/// DOMAIN\user (or user), password, and the notes hold the host/IP tags the user typed.
/// </summary>
public static class ProfileEngine
{
    public static bool BitwardenEnabled => Store.Settings.ProfileStorage != "pc" || Store.Settings.ProfileSync != "off";

    public static (string user, string domain) SplitLogin(string s)
    {
        s = (s ?? "").Trim();
        int bs = s.IndexOf('\\');
        if (bs > 0) return (s[(bs + 1)..], s[..bs]);
        int at = s.LastIndexOf('@');
        if (at > 0 && at < s.Length - 1 && !s.Contains(' ')) return (s[..at], s[(at + 1)..]);
        return (s, null);
    }

    public static string FullLogin(CredentialProfile p) =>
        string.IsNullOrEmpty(p.Domain) ? p.Username : p.Domain + "\\" + p.Username;

    // ------------------------------------------------------------------ apply to a session

    /// <summary>Fills a session's runtime credentials from its profile. Returns false only on user cancel.</summary>
    public static bool Apply(SessionInfo s, IWin32Window owner)
    {
        var p = Store.Profile(s.CredProfileId);
        if (p == null) return true; // profile removed — fall back to the session's own fields
        if (!string.IsNullOrEmpty(p.Username)) s.Username = p.Username;
        if (s.Protocol == Protocol.RDP && !string.IsNullOrEmpty(p.Domain)) s.Domain = p.Domain;
        s.UseAgent = p.UseAgent; s.AgentKeyFilter = p.AgentKeyFilter;
        if (p.UseKey && !string.IsNullOrWhiteSpace(p.KeyFile))
        {
            s.UseKey = true; s.KeyFile = p.KeyFile;
            if (!string.IsNullOrEmpty(p.KeyPassphrase)) s.KeyPassphrase = p.KeyPassphrase;
        }
        var pwd = ResolvePassword(p, owner);
        if (pwd != null) s.RuntimePassword = pwd;
        return true;
    }

    /// <summary>Profile password: from memory/disk, or pulled from Bitwarden for "bw" storage.</summary>
    static string ResolvePassword(CredentialProfile p, IWin32Window owner)
    {
        var local = p.EffectivePassword();
        if (!string.IsNullOrEmpty(local)) return local;
        if (!string.IsNullOrEmpty(p.BitwardenItemId) && Store.Settings.ProfileStorage == "bw")
        {
            if (!Bitwarden.EnsureUnlocked(owner)) return null;
            var it = Bitwarden.GetItem(p.BitwardenItemId);
            if (!string.IsNullOrEmpty(it?.Password)) { p.RuntimePassword = it.Password; return it.Password; }
        }
        return null;
    }

    // ------------------------------------------------------------------ save

    /// <summary>Stores a profile honouring the storage mode, then auto-syncs if enabled.</summary>
    public static void Save(CredentialProfile p, string plainPassword, IWin32Window owner)
    {
        p.Modified = DateTime.Now;
        if (Store.Settings.ProfileStorage == "bw")
        {
            p.PasswordEnc = null;                 // never on disk
            p.RuntimePassword = plainPassword;
        }
        else p.Password = plainPassword;          // "pc" and "both" keep it on disk (DPAPI)

        if (!Store.Profiles.Contains(p)) Store.Profiles.Add(p);
        Store.SaveProfiles();

        if (Store.Settings.ProfileSync == "auto" && Store.Settings.ProfileStorage != "pc")
        {
            try { PushOne(p, plainPassword, EnsureFolderUnlocked(owner)); Store.SaveProfiles(); }
            catch { /* auto-sync is best-effort; manual sync reports errors */ }
        }
    }

    public static void Delete(CredentialProfile p, IWin32Window owner)
    {
        Store.Profiles.Remove(p);
        Store.SaveProfiles();
        if (!string.IsNullOrEmpty(p.BitwardenItemId) && Store.Settings.ProfileStorage != "pc" && Bitwarden.IsUnlocked)
            try { Bitwarden.DeleteItem(p.BitwardenItemId); } catch { }
    }

    // ------------------------------------------------------------------ sync

    static string EnsureFolderUnlocked(IWin32Window owner)
    {
        if (!Bitwarden.EnsureUnlocked(owner)) throw new OperationCanceledException();
        return Bitwarden.EnsureFolder(Store.Settings.BitwardenFolder);
    }

    static void PushOne(CredentialProfile p, string password, string folderId)
    {
        p.BitwardenItemId = Bitwarden.UpsertLogin(p.BitwardenItemId, p.Name, FullLogin(p),
            password ?? p.EffectivePassword() ?? "", p.Tags ?? "", folderId);
    }

    /// <summary>Full two-way sync. Returns a short result line; throws OperationCanceledException on cancel.</summary>
    public static string SyncNow(IWin32Window owner)
    {
        var folderId = EnsureFolderUnlocked(owner);
        int pushed = 0, pulled = 0;

        // push every PC profile into the vault
        foreach (var p in Store.Profiles.ToList())
        {
            try { PushOne(p, null, folderId); pushed++; } catch { }
        }

        // pull vault items from the RemoteHub folder that aren't linked yet
        var items = Bitwarden.Items(refresh: true).Where(i => !i.IsSshKey && i.FolderId == folderId).ToList();
        foreach (var it in items)
        {
            if (Store.Profiles.Any(p => p.BitwardenItemId == it.Id)) continue;
            var (user, dom) = SplitLogin(it.User);
            var p = new CredentialProfile
            {
                Name = it.Name ?? L.T("Профиль"),
                Username = user, Domain = dom ?? "",
                Tags = it.Notes ?? "",
                BitwardenItemId = it.Id,
                Modified = DateTime.Now
            };
            if (Store.Settings.ProfileStorage == "bw") p.RuntimePassword = it.Password;
            else p.Password = it.Password ?? "";
            Store.Profiles.Add(p);
            pulled++;
        }

        Store.Settings.ProfileSyncedAt = DateTime.Now;
        Store.SaveProfiles(); Store.SaveSettings();
        return L.F("Отправлено в Bitwarden: {0}, получено: {1}.", pushed, pulled);
    }

    static readonly char[] TagSeps = { ' ', '\n', '\r', ',', ';', '\t' };

    /// <summary>
    /// A session bound to a profile adds "protocol-host" (e.g. ssh-10.0.0.5) to the profile's tags, so the profile
    /// is also found for that server by its tag. Nothing is added when a tag for this host is already there
    /// (also ssh-/sftp- for each other, or an exact user@host one). True if the tag was added.
    /// </summary>
    public static bool AddHostTag(SessionInfo s, bool save = true)
    {
        if (s == null || s.CredSource != "profile" || string.IsNullOrEmpty(s.CredProfileId)) return false;
        if (s.Protocol is Protocol.Local or Protocol.Serial) return false;
        var host = (s.Host ?? "").Trim();
        if (host.Length == 0 || host.Any(char.IsWhiteSpace)) return false;
        var p = Store.Profiles.FirstOrDefault(x => x.Id == s.CredProfileId);
        if (p == null) return false;

        var protos = s.Protocol switch
        {
            Protocol.SSH => new[] { "ssh", "sftp" },
            Protocol.SFTP => new[] { "sftp", "ssh" },
            Protocol.FTP => new[] { "ftp", "ftps" },
            _ => new[] { s.Protocol.ToString().ToLowerInvariant() }
        };
        var have = (p.Tags ?? "").Split(TagSeps, StringSplitOptions.RemoveEmptyEntries);
        bool covered = have.Any(tok => protos.Any(pr =>
            tok.Equals($"{pr}-{host}", StringComparison.OrdinalIgnoreCase) ||
            (tok.StartsWith(pr + "-", StringComparison.OrdinalIgnoreCase) && tok.EndsWith("@" + host, StringComparison.OrdinalIgnoreCase))));
        if (covered) return false;

        var tags = (p.Tags ?? "").TrimEnd();
        p.Tags = (tags.Length > 0 ? tags + "\n" : "") + $"{protos[0]}-{host}";
        p.Modified = DateTime.Now;
        Diag.Info("profile", "host tag added to a profile");
        if (!save) return true;
        Store.SaveProfiles();
        // automatic sync: update the vault copy now if it is open; otherwise the next sync does it
        if (Store.Settings.ProfileSync == "auto" && Store.Settings.ProfileStorage != "pc" && Bitwarden.IsUnlocked)
        {
            try { PushOne(p, null, Bitwarden.EnsureFolder(Store.Settings.BitwardenFolder)); Store.SaveProfiles(); } catch { }
        }
        return true;
    }

    /// <summary>Runs on unlock / startup when sync is automatic.</summary>
    public static void AutoSyncIfDue(IWin32Window owner)
    {
        if (Store.Settings.ProfileSync != "auto" || Store.Settings.ProfileStorage == "pc") return;
        try { SyncNow(owner); } catch { }
    }
}
