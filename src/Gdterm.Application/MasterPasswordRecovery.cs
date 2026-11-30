using System.Threading.Tasks;
using Gdterm.KeePass;
using Gdterm.Security;
using Gdterm.Security.Models;

namespace Gdterm.ApplicationServices
{
    /// <summary>Rebuild missing password configuration only after verifying the existing encrypted vault.</summary>
    public static class MasterPasswordRecovery
    {
        public static async Task<MasterPasswordConfig> VerifyExistingVaultAsync(string vaultPath, string password)
        {
            using (var existing = new KeePassService(vaultPath))
            {
                if (!await existing.OpenExistingAsync(password)) return null;
                return SecurityManager.CreatePasswordConfig(password);
            }
        }
    }
}
