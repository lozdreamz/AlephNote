using AlephNote.PluginInterface;
using AlephNote.PluginInterface.Impl;
using AlephNote.PluginInterface.Util;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AlephNote.Plugins.Filesystem
{
	public class FilesystemConnection : BasicRemoteConnection
	{
		private readonly FilesystemConfig _config;
		private readonly AlephLogger _logger;
		private readonly Dictionary<Guid, string> _paths = new Dictionary<Guid, string>();
		private readonly HashSet<Guid> _pendingDeletions = new HashSet<Guid>();
		private string _root;

		public FilesystemConnection(AlephLogger log, FilesystemConfig config)
		{
			_config = config;
			_logger = log;
		}

		public override void StartSync(IRemoteStorageSyncPersistance data, List<INote> localnotes, List<INote> localdeletednotes)
		{
			if (string.IsNullOrWhiteSpace(_config.Folder))
				throw new IOException("Select a folder for the Filesystem account.");
			if (_config.SearchDepth < FilesystemPlugin.MIN_SEARCH_DEPTH || _config.SearchDepth > FilesystemPlugin.MAX_SEARCH_DEPTH)
				throw new IOException("The Filesystem account has an invalid search depth.");

			_root = Path.GetFullPath(_config.Folder);
			if (_root.Length > Path.GetPathRoot(_root).Length)
				_root = _root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

			var ids = new HashSet<Guid>();
			foreach (var note in localnotes.Concat(localdeletednotes).Cast<FilesystemNote>())
			{
				if (note.ID == Guid.Empty || !ids.Add(note.ID))
					throw new IOException($"Invalid or duplicate local Filesystem note GUID '{note.ID}'.");

				if (!string.IsNullOrEmpty(note.PathRemote))
				{
					var path = GetPathInRoot(note.PathRemote);
					if (!TryGetNoteId(path, out var fileId) || fileId != note.ID)
						throw new IOException($"The saved path '{path}' is not a Markdown file for note '{note.ID}'. Use a new Filesystem account or explicitly import legacy notes.");

					CheckDirectoryChain(Path.GetDirectoryName(path), true);
				}
			}

			_paths.Clear();
			_pendingDeletions.Clear();
			_pendingDeletions.UnionWith(localdeletednotes.Cast<FilesystemNote>().Select(n => n.ID));
			CheckDirectoryChain(_root);
			ScanFolder(_root, _config.SearchDepth);
			_logger.Debug(FilesystemPlugin.Name, $"Found {_paths.Count} Markdown notes in directory scan");
		}

		public override void FinishSync(out bool immediateResync)
		{
			_paths.Clear();
			_pendingDeletions.Clear();
			immediateResync = false;
		}

		public override bool NeedsUpload(INote inote)
		{
			var note = (FilesystemNote)inote;
			return !note.IsConflictNote && (!note.IsRemoteSaved || string.IsNullOrEmpty(note.PathRemote));
		}

		public override bool NeedsDownload(INote inote)
		{
			var note = (FilesystemNote)inote;
			if (note.IsConflictNote || NeedsUpload(note)) return false;
			if (!_paths.TryGetValue(note.ID, out var path)) return true;

			var remote = ReadNote(path, note.ID);
			return remote.RemoteRevision != note.RemoteRevision || !PathsEqual(path, note.PathRemote) ||
			       remote.ModificationDate != note.ModificationDate;
		}

		public override RemoteUploadResult UploadNoteToRemote(ref INote inote, out INote conflict, out bool keepNoteRemoteDirtyWithConflict, ConflictResolutionStrategy strategy)
		{
			var note = (FilesystemNote)inote;
			var isBound = !string.IsNullOrEmpty(note.PathRemote);
			conflict = null;
			keepNoteRemoteDirtyWithConflict = false;

			if (!_paths.TryGetValue(note.ID, out var existingPath))
			{
				if (isBound)
					throw new IOException($"The saved file for note '{note.ID}' disappeared. The local changes were kept.");

				Publish(note, GetDestination(note), null);
				return RemoteUploadResult.Uploaded;
			}

			var remote = ReadNote(existingPath, note.ID);
			var folderChanged = !isBound || !note.Path.EqualsWithCase(note.RemoteFolder);
			var destination = folderChanged ? GetDestination(note) : existingPath;
			var samePath = PathsEqual(existingPath, destination);
			var sameContent = note.Title == remote.Title && note.Text == remote.Text && note.IsLocked == remote.IsLocked &&
			                  note.IsPinned == remote.IsPinned && note.Tags.SequenceEqual(remote.Tags, StringComparer.Ordinal);
			// Creation time and extensions belong to the current file. A local edit cannot change them.

			if (samePath && sameContent)
			{
				AcceptRemoteLocation(note, remote);
				note.PathRemote = remote.PathRemote;
				note.RemoteRevision = remote.RemoteRevision;
				note.RemoteFolder = note.Path;
				note.CopyStorageMetadataFrom(remote);
				note.SetModificationDate(remote.ModificationDate);
				return RemoteUploadResult.UpToDate;
			}

			if (!isBound || string.IsNullOrEmpty(note.RemoteRevision))
				throw new IOException($"A Markdown file with GUID '{note.ID}' already exists at '{existingPath}'. Local changes were kept.");

			// A folder that differs only in case can resolve to the original file on Windows.
			if (samePath) destination = existingPath;

			if (remote.RemoteRevision != note.RemoteRevision)
			{
				switch (strategy)
				{
					case ConflictResolutionStrategy.UseClientVersion:
					case ConflictResolutionStrategy.UseClientCreateConflictFile:
						conflict = remote;
						AcceptRemoteLocation(note, remote);
						Publish(note, destination, remote);
						return RemoteUploadResult.Conflict;

					case ConflictResolutionStrategy.UseServerVersion:
					case ConflictResolutionStrategy.UseServerCreateConflictFile:
						conflict = note;
						inote = remote;
						return RemoteUploadResult.Conflict;

					case ConflictResolutionStrategy.ManualMerge:
						conflict = remote;
						note.PathRemote = remote.PathRemote;
						note.RemoteRevision = remote.RemoteRevision;
						keepNoteRemoteDirtyWithConflict = true;
						return RemoteUploadResult.Conflict;

					default:
						throw new ArgumentOutOfRangeException(nameof(strategy));
				}
			}

			AcceptRemoteLocation(note, remote);
			Publish(note, destination, remote);
			return RemoteUploadResult.Uploaded;
		}

		public override RemoteDownloadResult UpdateNoteFromRemote(INote inote)
		{
			var note = (FilesystemNote)inote;
			if (!_paths.TryGetValue(note.ID, out var path))
			{
				CheckStillMissing(note);
				return RemoteDownloadResult.DeletedOnRemote;
			}

			var remote = ReadNote(path, note.ID);
			if (remote.RemoteRevision == note.RemoteRevision && PathsEqual(path, note.PathRemote) &&
			    remote.ModificationDate == note.ModificationDate)
				return RemoteDownloadResult.UpToDate;

			if (PathsEqual(path, note.PathRemote))
			{
				using (remote.SuppressDirtyChanges()) remote.Path = note.Path;
			}
			remote.RemoteFolder = remote.Path;
			note.ApplyUpdatedData(remote);
			return RemoteDownloadResult.Updated;
		}

		public override List<string> ListMissingNotes(List<INote> localnotes)
		{
			var localIds = new HashSet<Guid>(localnotes.Cast<FilesystemNote>().Select(n => n.ID));
			localIds.UnionWith(_pendingDeletions);
			return _paths.Where(p => !localIds.Contains(p.Key)).Select(p => p.Value).ToList();
		}

		public override INote DownloadNote(string path, out bool success)
		{
			if (TryGetNoteId(path, out var id) && _paths.TryGetValue(id, out var scannedPath) && PathsEqual(scannedPath, path))
			{
				try
				{
					var note = ReadNote(scannedPath, id);
					success = true;
					return note;
				}
				catch (FileNotFoundException)
				{
					// The file disappeared after the scan.
				}
			}

			success = false;
			return null;
		}

		public override void DeleteNote(INote inote)
		{
			var note = (FilesystemNote)inote;
			if (note.IsConflictNote || string.IsNullOrEmpty(note.PathRemote)) return;

			if (!_paths.TryGetValue(note.ID, out var path))
			{
				CheckStillMissing(note);
				return;
			}

			var remote = ReadNote(path, note.ID);
			if (!PathsEqual(path, note.PathRemote) || remote.RemoteRevision != note.RemoteRevision)
				throw new IOException($"The note '{note.ID}' was moved or changed on disk. The file at '{path}' was kept.");

			FilesystemFile.Delete(remote);
			_paths.Remove(note.ID);
			CleanEmptyFolder(Path.GetDirectoryName(path));
		}

		private void ScanFolder(string directory, int depth)
		{
			foreach (var path in Directory.EnumerateFiles(directory))
			{
				if (FilesystemFile.IsRecoveryFile(path))
					throw new IOException($"An interrupted Filesystem operation left a recovery file at '{path}'. Review it before synchronizing.");

				if (!TryGetNoteId(path, out var id)) continue;
				if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
					throw new IOException($"Cannot synchronize a linked Markdown file: '{path}'.");
				if (_paths.TryGetValue(id, out var other))
					throw new IOException($"Duplicate note GUID '{id}' in '{other}' and '{path}'. Both files were kept.");

				_paths.Add(id, path);
			}

			if (depth == 1) return;
			foreach (var subdirectory in Directory.EnumerateDirectories(directory))
			{
				CheckDirectory(subdirectory, false);
				ScanFolder(subdirectory, depth - 1);
			}
		}

		private FilesystemNote ReadNote(string path, Guid id)
		{
			CheckDirectoryChain(Path.GetDirectoryName(path));
			var bytes = FilesystemFile.Read(path, out var isLocked, out var revision);
			var markdown = FilesystemMarkdown.Read(bytes, path);
			var info = new FileInfo(path);
			var folder = ANFileSystemUtil.GetDirectoryPath(_root, info.DirectoryName);
			var note = new FilesystemNote(id, _config);

			using (note.SuppressDirtyChanges())
			{
				note.ApplyMarkdown(markdown);
				note.Path = folder;
				note.SetModificationDate(info.LastWriteTimeUtc);
				note.IsLocked = isLocked;
				note.PathRemote = path;
				note.RemoteRevision = revision;
				note.RemoteFolder = folder;
			}
			return note;
		}

		private void Publish(FilesystemNote note, string path, FilesystemNote previous)
		{
			var bytes = FilesystemMarkdown.Write(note, previous);
			var directory = Path.GetDirectoryName(path);
			CheckDirectoryChain(directory, true);
			Directory.CreateDirectory(directory);
			CheckDirectoryChain(directory);
			if (previous != null) CheckDirectoryChain(Path.GetDirectoryName(previous.PathRemote));

			FilesystemFile.Publish(path, bytes, note.IsLocked, previous);
			_paths[note.ID] = path;

			if (previous != null) note.CopyStorageMetadataFrom(previous);
			note.PathRemote = path;
			note.RemoteRevision = FilesystemFile.GetRevision(bytes, note.IsLocked);
			note.RemoteFolder = note.Path;
			note.SetModificationDate(File.GetLastWriteTimeUtc(path));
			if (previous != null && !PathsEqual(path, previous.PathRemote))
				CleanEmptyFolder(Path.GetDirectoryName(previous.PathRemote));
		}

		private static void AcceptRemoteLocation(FilesystemNote note, FilesystemNote remote)
		{
			if (!string.IsNullOrEmpty(note.PathRemote) &&
			    !PathsEqual(note.PathRemote, remote.PathRemote) &&
			    note.Path.EqualsWithCase(note.RemoteFolder))
			{
				using (note.SuppressDirtyChanges()) note.Path = remote.Path;
			}
		}

		private string GetDestination(FilesystemNote note)
		{
			if (note.Path.Count >= _config.SearchDepth)
				throw new IOException($"The destination folder for note '{note.ID}' exceeds the configured search depth.");
			return GetPathInRoot(note.GetPath(_config));
		}

		private string GetPathInRoot(string path)
		{
			var fullPath = Path.GetFullPath(path);
			var prefix = _root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
				? _root : _root + Path.DirectorySeparatorChar;
			if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
				throw new IOException($"The note path '{fullPath}' is outside the configured folder '{_root}'.");

			return fullPath;
		}

		private void CheckStillMissing(FilesystemNote note)
		{
			var path = GetPathInRoot(note.PathRemote);
			CheckDirectoryChain(Path.GetDirectoryName(path), true);
			if (FilesystemFile.GetAttributesIfPresent(path).HasValue)
				throw new IOException($"The note appeared at '{path}' after the directory scan. Synchronize again.");
		}

		private static void CheckDirectoryChain(string directory, bool allowMissing = false)
		{
			var parent = Path.GetDirectoryName(directory);
			if (parent != null) CheckDirectoryChain(parent, allowMissing);
			CheckDirectory(directory, allowMissing);
		}

		private static void CheckDirectory(string directory, bool allowMissing)
		{
			var attributes = FilesystemFile.GetAttributesIfPresent(directory);
			if (!attributes.HasValue && allowMissing) return;
			if (!attributes.HasValue || (attributes.Value & FileAttributes.Directory) == 0)
				throw new IOException($"Expected a note folder at '{directory}'.");
			if ((attributes.Value & FileAttributes.ReparsePoint) != 0)
				throw new IOException($"Cannot synchronize through a linked folder: '{directory}'.");
		}

		private void CleanEmptyFolder(string directory)
		{
			if (PathsEqual(directory, _root)) return;
			try
			{
				CheckDirectoryChain(directory);
				ANFileSystemUtil.DeleteFolderIfEmpty(FilesystemPlugin.Name, _logger, _root, directory);
			}
			catch (IOException e)
			{
				_logger.Debug(FilesystemPlugin.Name, $"Could not clean up note folder '{directory}': {e.Message}");
			}
			catch (UnauthorizedAccessException e)
			{
				_logger.Debug(FilesystemPlugin.Name, $"Could not clean up note folder '{directory}': {e.Message}");
			}
		}

		private static bool PathsEqual(string first, string second)
		{
			return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
		}

		internal static bool TryGetNoteId(string path, out Guid id)
		{
			var fileName = Path.GetFileNameWithoutExtension(path);
			id = Guid.Empty;
			return string.Equals(Path.GetExtension(path), NoteFormat.Extension, StringComparison.OrdinalIgnoreCase) &&
			       fileName.Length == NoteFormat.UuidLength && Guid.TryParseExact(fileName, NoteFormat.UuidFormat, out id) && id != Guid.Empty;
		}
	}
}
