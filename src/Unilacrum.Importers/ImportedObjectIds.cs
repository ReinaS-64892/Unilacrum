// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Globalization;
using System.IO.Hashing;
using System.Text;

namespace Unilacrum.Importers
{
    /// <summary>Source file IDs shared by model and scripted imports.</summary>
    public static class ImportedObjectIds
    {
        public static long FileId(string type, string key, int occurrence = 0)
        {
            if (occurrence < 0) throw new ArgumentOutOfRangeException(nameof(occurrence));
            string identity = $"Type:{type}->{key}" + occurrence.ToString(CultureInfo.InvariantCulture);
            return unchecked((long)XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(identity)));
        }

        /// <summary>Project a local source ID into the containing prefab.</summary>
        public static long Instance(long source, long instance) => (source ^ instance) & long.MaxValue;
    }
}
