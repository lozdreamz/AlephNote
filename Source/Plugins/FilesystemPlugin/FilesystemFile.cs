using System;
using System.IO;
using System.Security.Cryptography;

namespace AlephNote.Plugins.Filesystem
{
	internal static class FilesystemFile
	{
		private const string WorkFilePrefix = ".alephnote-";
		private const string BackupExtension = ".bak";

		public static bool IsRecoveryFile(string path)
		{
			var name = Path.GetFileName(path);
			return name.StartsWith(WorkFilePrefix, StringComparison.OrdinalIgnoreCase) &&
			       name.EndsWith(BackupExtension, StringComparison.OrdinalIgnoreCase);
		}

		public static FileAttributes? GetAttributesIfPresent(string path)
		{
			try
			{
				return File.GetAttributes(path);
			}
			catch (FileNotFoundException)
			{
				return null;
			}
			catch (DirectoryNotFoundException)
			{
				return null;
			}
		}

		public static byte[] Read(string path, out bool isLocked, out string revision)
		{
			CheckRegularFile(path);
			using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
			using (var data = new MemoryStream())
			{
				isLocked = IsReadOnly(File.GetAttributes(path));
				file.CopyTo(data);
				var bytes = data.ToArray();
				revision = GetRevision(bytes, isLocked);
				return bytes;
			}
		}

		public static string GetRevision(byte[] bytes, bool isLocked)
		{
			using (var sha = SHA256.Create())
				return FormatRevision(sha.ComputeHash(bytes), isLocked);
		}

		public static void Publish(string destination, byte[] bytes, bool isLocked, FilesystemNote previous)
		{
			if ((previous == null || !string.Equals(previous.PathRemote, destination, StringComparison.OrdinalIgnoreCase)) &&
			    GetAttributesIfPresent(destination).HasValue)
				throw new IOException($"The note destination '{destination}' is already occupied.");

			var staging = GetWorkPath(destination, ".tmp");
			var staged = false;
			try
			{
				using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
				{
					staged = true;
					file.Write(bytes, 0, bytes.Length);
					file.Flush(true);
				}

				if (isLocked) SetReadOnly(staging, true);

				if (previous == null)
					File.Move(staging, destination);
				else
					RemoveOriginal(previous, () => File.Move(staging, destination));

				staged = false;
			}
			finally
			{
				if (staged && File.Exists(staging)) DeleteWorkFile(staging);
			}
		}

		public static void Delete(FilesystemNote previous)
		{
			RemoveOriginal(previous, () => { });
		}

		private static void RemoveOriginal(FilesystemNote previous, Action publish)
		{
			var source = previous.PathRemote;
			var backup = GetWorkPath(source, BackupExtension);

			// Keep the original until the new file is published, even if a different
			// process changes the source or creates the destination in the meantime.
			CheckRegularFile(source);
			using (var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
			{
				var revision = ReadRevision(file, source);
				if (revision != previous.RemoteRevision)
					throw new IOException($"The note changed on disk: '{source}'. Synchronize again before retrying.");

				File.Move(source, backup);
				try
				{
					CheckRegularFile(backup);
					using (var moved = new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
					{
						if (ReadRevision(moved, backup) != revision)
							throw new IOException($"The note was replaced on disk during synchronization: '{source}'.");

						publish();
					}
				}
				catch (Exception error)
				{
					try
					{
						File.Move(backup, source);
					}
					catch (Exception restoreError)
					{
						throw new IOException($"Could not restore '{source}'. The displaced file was kept at '{backup}'.",
							new AggregateException(error, restoreError));
					}
					throw;
				}
			}

			try
			{
				CheckRegularFile(backup);
				using (var moved = new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
				{
					if (ReadRevision(moved, backup) != previous.RemoteRevision)
						throw new IOException("The recovery file changed during synchronization.");

					DeleteWorkFile(backup);
				}
			}
			catch (Exception e)
			{
				throw new IOException($"Could not safely remove the recovery file '{backup}'.", e);
			}
		}

		private static string ReadRevision(Stream file, string path)
		{
			using (var sha = SHA256.Create())
				return FormatRevision(sha.ComputeHash(file), IsReadOnly(File.GetAttributes(path)));
		}

		private static string FormatRevision(byte[] hash, bool isLocked)
		{
			return (isLocked ? "1:" : "0:") + Convert.ToBase64String(hash);
		}

		private static bool IsReadOnly(FileAttributes attributes) => (attributes & FileAttributes.ReadOnly) != 0;

		private static void CheckRegularFile(string path)
		{
			if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
				throw new IOException($"Expected a regular note file: '{path}'.");
		}

		private static string GetWorkPath(string path, string extension)
		{
			var noteId = Path.GetFileNameWithoutExtension(path);
			var operationId = Guid.NewGuid().ToString("N");
			return Path.Combine(Path.GetDirectoryName(path), $"{WorkFilePrefix}{noteId}-{operationId}{extension}");
		}

		private static void SetReadOnly(string path, bool isReadOnly)
		{
			var attributes = File.GetAttributes(path);
			File.SetAttributes(path, isReadOnly ? attributes | FileAttributes.ReadOnly : attributes & ~FileAttributes.ReadOnly);
		}

		private static void DeleteWorkFile(string path)
		{
			CheckRegularFile(path);
			if (IsReadOnly(File.GetAttributes(path))) SetReadOnly(path, false);
			File.Delete(path);
		}
	}
}
