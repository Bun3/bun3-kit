#nullable enable
using System;
using System.IO;
using System.Security;
using Bun3.Gameplay.Tags;
using UnityEditor;

namespace Bun3.Gameplay.Editor.Tags
{
    /// <summary>Holds the single immutable catalog that passed binary verification for the current Unity play transition.</summary>
    public static class GameplayTagPlaySessionCatalog
    {
        private const string PathKey = "Bun3.Gameplay.Tags.PlaySession.Path";
        private const string CatalogIdKey = "Bun3.Gameplay.Tags.PlaySession.CatalogId";
        private const string FingerprintKey = "Bun3.Gameplay.Tags.PlaySession.Fingerprint";

        /// <summary>Catalog prepared by the active play transition; null in normal edit mode.</summary>
        public static TagCatalog? Current
        {
            get;
            private set;
        }

        internal static void Freeze(TagCatalog catalog)
        {
            if (catalog is null)
            {
                throw new ArgumentNullException(nameof(catalog));
            }

            if (Current is not null && !ReferenceEquals(Current, catalog))
            {
                throw new InvalidOperationException("The active Play session Catalog is already frozen.");
            }

            Current = catalog;
        }

        internal static void RememberPrepared(TagCatalog catalog, string binaryPath)
        {
            if (catalog is null)
            {
                throw new ArgumentNullException(nameof(catalog));
            }

            if (binaryPath is null)
            {
                throw new ArgumentNullException(nameof(binaryPath));
            }

            SessionState.SetString(PathKey, Path.GetFullPath(binaryPath));
            SessionState.SetString(CatalogIdKey, catalog.CatalogId);
            SessionState.SetString(FingerprintKey, Convert.ToBase64String(catalog.Fingerprint.ToArray()));
        }

        internal static bool TryRestorePrepared(out string diagnostic)
        {
            if (Current is not null)
            {
                diagnostic = string.Empty;
                return true;
            }

            try
            {
                var path = SessionState.GetString(PathKey, string.Empty);
                var catalogId = SessionState.GetString(CatalogIdKey, string.Empty);
                var fingerprintText = SessionState.GetString(FingerprintKey, string.Empty);
                if (path.Length == 0 && catalogId.Length == 0 && fingerprintText.Length == 0)
                {
                    diagnostic = "No prepared GameplayTag Catalog exists for this Play transition.";
                    return false;
                }

                _ = TagCatalogDevelopmentPath.Get(catalogId, Path.GetTempPath());

                var fingerprint = Convert.FromBase64String(fingerprintText);
                if (fingerprint.Length != 32)
                {
                    throw new ArgumentException(
                        "Prepared Catalog fingerprint must contain exactly 32 bytes.",
                        nameof(fingerprintText)
                    );
                }

                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                {
                    throw new ArgumentException("Prepared Catalog path must be a non-blank full path.", nameof(path));
                }

                path = Path.GetFullPath(path);
                if (!File.Exists(path))
                {
                    throw new FileNotFoundException("Prepared Catalog binary does not exist.", path);
                }

                using var input = File.OpenRead(path);
                var catalog = TagCatalogBinary.Load(
                    input,
                    TagCatalogExpectations.ForPreparedDevelopment(catalogId, fingerprint)
                );
                Freeze(catalog);
                diagnostic = string.Empty;
                return true;
            }
            catch (Exception exception)
                when (exception is IOException
                    || exception is UnauthorizedAccessException
                    || exception is SecurityException
                    || exception is ArgumentException
                    || exception is NotSupportedException
                    || exception is FormatException
                    || exception is TagCatalogFormatException
                    || exception is TagCatalogCompatibilityException
                )
            {
                Current = null;
                diagnostic = "Prepared GameplayTag Catalog could not be restored: " + exception.Message;
                ForgetPrepared();
                return false;
            }
        }

        internal static void Clear()
        {
            Current = null;
            ForgetPrepared();
        }

        private static void ForgetPrepared()
        {
            SessionState.EraseString(PathKey);
            SessionState.EraseString(CatalogIdKey);
            SessionState.EraseString(FingerprintKey);
        }
    }
}
