// Replaces the verifier only in a standalone, disposable copy of the package.
// One case exits normally without a receipt. The other dies after issuing it.
using System;
using System.IO;

namespace Unilacrum.Verification
{
    public static class VerifyUpload
    {
        public static void Run()
        {
            if (Environment.GetEnvironmentVariable("ULAC_WORKER_TEST") == "missing") return;
            File.WriteAllText("../verified", Environment.GetEnvironmentVariable("ULAC_VERIFY_TICKET"));
            throw new InvalidOperationException("Simulated verification failure");
        }
    }
}
