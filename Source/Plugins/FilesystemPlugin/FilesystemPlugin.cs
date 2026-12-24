using AlephNote.PluginInterface;
using AlephNote.PluginInterface.Impl;
using AlephNote.PluginInterface.Util;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;

namespace AlephNote.Plugins.Filesystem
{
	public class FilesystemPlugin : BasicRemotePlugin, INoteFileImporter //TODO Option for FileWatcher
	{
		public static readonly Version Version = GetInformationalVersion(typeof(FilesystemPlugin).GetTypeInfo().Assembly);
		public const string Name = "FilesystemPlugin";

		public override bool SupportsPinning                   => true;
		public override bool SupportsLocking                   => true;
		public override bool SupportsNativeDirectories         => true;
		public override bool SupportsTags                      => true;
		public override bool SupportsDownloadMultithreading    => false;
		public override bool SupportsNewDownloadMultithreading => false;
		public override bool SupportsUploadMultithreading      => false;

		public const int MIN_SEARCH_DEPTH =  1;
		public const int MAX_SEARCH_DEPTH = 16;

		private AlephLogger logger;

		public FilesystemPlugin() : base("Filesystem", Version, Guid.Parse("a430b7ef-3526-4cbf-a304-8208de18efb5"))
		{
			//
		}

		public override void Init(AlephLogger l)
		{
			logger = l;
		}

		public override IRemoteStorageConfiguration CreateEmptyRemoteStorageConfiguration()
		{
			return new FilesystemConfig();
		}

		public override IRemoteStorageConnection CreateRemoteStorageConnection(IWebProxy proxy, IRemoteStorageConfiguration config, HierarchyEmulationConfig hConfig)
		{
			return new FilesystemConnection(logger, (FilesystemConfig)config);
		}

		public override INote CreateEmptyNote(IRemoteStorageConnection iconn, IRemoteStorageConfiguration cfg)
		{
			return new FilesystemNote(Guid.NewGuid(), (FilesystemConfig)cfg);
		}

		public bool TryImportNoteFile(INote note, string path)
		{
			if (!FilesystemConnection.TryGetNoteId(path, out _)) return false;

			var markdown = FilesystemMarkdown.Read(File.ReadAllBytes(path), path);
			((FilesystemNote)note).ApplyMarkdown(markdown);
			return true;
		}

		public override IRemoteStorageSyncPersistance CreateEmptyRemoteSyncData()
		{
			return new FilesystemData();
		}

		protected override IEnumerable<Tuple<string, string>> CreateHelpTexts()
		{
			yield return Tuple.Create("SearchDepth", "The maximum folder depth for notes. Files in deeper nesting levels will be ignored.");
		}
	}
}
