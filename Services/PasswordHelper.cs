using System;

namespace StoresManagementSystem.Services
{
    public static class PasswordHelper
    {
        public static string Hash(string plainPassword)
        {
            return BCrypt.Net.BCrypt.HashPassword(plainPassword);
        }

        public static bool IsHashed(string storedPassword)
        {
            return !string.IsNullOrEmpty(storedPassword) &&
                   (storedPassword.StartsWith("$2a$") ||
                    storedPassword.StartsWith("$2b$") ||
                    storedPassword.StartsWith("$2y$"));
        }

        // Verifies against a bcrypt hash, or falls back to a legacy plain-text comparison
        // so existing accounts keep working until they're upgraded on next successful login.
        public static bool Verify(string plainPassword, string storedPassword)
        {
            if (IsHashed(storedPassword))
            {
                return BCrypt.Net.BCrypt.Verify(plainPassword, storedPassword);
            }

            return string.Equals(storedPassword, plainPassword, StringComparison.OrdinalIgnoreCase);
        }
    }
}
