using System;

namespace XCraft.Core
{
    public enum AccountType
    {
        Offline = 0,
        Microsoft = 1,
        Authlib = 2
    }

    /// <summary>一个登录态。启动参数、账户列表、配置持久化都用它。</summary>
    public class Account
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public AccountType Type { get; set; } = AccountType.Offline;
        public string Name { get; set; } = "Steve";
        public string Uuid { get; set; } = "";
        public string AccessToken { get; set; } = "0";
        public string RefreshToken { get; set; } = "";
        public long ExpiresAt { get; set; }
        public string SkinApiRoot { get; set; } = "";
        public string SkinApiName { get; set; } = "";
        public string LocalSkinId { get; set; } = "";
        public bool SlimSkin { get; set; }
        public string ProfileSkinPng { get; set; } = "";
        public bool ProfileSkinSlim { get; set; }

        public string TypeName
        {
            get
            {
                switch (Type)
                {
                    case AccountType.Microsoft: return "微软正版";
                    case AccountType.Authlib: return "皮肤站 · " + (string.IsNullOrEmpty(SkinApiName) ? "第三方" : SkinApiName);
                    default: return "离线";
                }
            }
        }

        public string Display => Name + "（" + TypeName + "）";

        public string UuidNoDash => (Uuid ?? "").Replace("-", "").ToLowerInvariant();

        public bool IsExpired(long nowUnix)
        {
            return Type == AccountType.Microsoft && ExpiresAt > 0 && nowUnix > ExpiresAt - 300;
        }

        public Account Clone()
        {
            return new Account
            {
                Id = Id,
                Type = Type,
                Name = Name,
                Uuid = Uuid,
                AccessToken = AccessToken,
                RefreshToken = RefreshToken,
                ExpiresAt = ExpiresAt,
                SkinApiRoot = SkinApiRoot,
                SkinApiName = SkinApiName,
                LocalSkinId = LocalSkinId,
                SlimSkin = SlimSkin,
                ProfileSkinPng = ProfileSkinPng,
                ProfileSkinSlim = ProfileSkinSlim
            };
        }

        public override string ToString() => Display;
    }
}
