using AlephNote.PluginInterface;
using AlephNote.PluginInterface.Impl;
using System;
using System.IO;
using System.Text;
using System.Xml.Linq;
using AlephNote.PluginInterface.Util;
using System.Linq;
using AlephNote.PluginInterface.Datatypes;
using MSHC.Lang.Collections;

namespace AlephNote.Plugins.Filesystem
{
	class FilesystemNote : BasicHierarchicalNote, IConcurrentUploadNote
	{
		private Guid _id;
		public Guid ID { get { return _id; } set { _id = value; OnPropertyChanged(); } }

		private string _text = "";
		public override string Text { get { return _text; } set { _text = value; OnPropertyChanged(); } }

		private string _title = "";
		public override string Title { get { return _title; } set { _title = value; OnPropertyChanged(); } }

		private DirectoryPath _path = DirectoryPath.Root();
		public override DirectoryPath Path { get { return _path; } set { _path = value; OnPropertyChanged(); } }

		private string _pathRemote = "";
		public string PathRemote { get { return _pathRemote; } set { _pathRemote = value; OnPropertyChanged(); } }
		public string RemoteRevision { get; set; } = "";
		public DirectoryPath RemoteFolder { get; set; } = DirectoryPath.Root();
		public long LocalChangeVersion { get; private set; }

		private DateTimeOffset _creationDate = DateTimeOffset.FromUnixTimeMilliseconds(0);
		public override DateTimeOffset CreationDate { get { return _creationDate; } set { _creationDate = value; OnPropertyChanged(); } }

		private DateTimeOffset _modificationDate = DateTimeOffset.Now;
		public override DateTimeOffset ModificationDate { get { return _modificationDate; } }
		public void SetModificationDate(DateTimeOffset value) { _modificationDate = value; OnPropertyChanged(); }

		private readonly SimpleTagList _tags = new SimpleTagList();
		public override TagList Tags { get { return _tags; } }

		public override bool IsPinned { get { return false; } set { /* no */ } }

		private bool _isLocked = false;
		public override bool IsLocked { get { return _isLocked; } set { _isLocked = value; OnPropertyChanged(); } }

		private readonly FilesystemConfig _config;

		public FilesystemNote(Guid uid, FilesystemConfig cfg)
		{
			_id = uid;
			_config = cfg;
			_creationDate = DateTimeOffset.Now;
		}

		public string GetPath(FilesystemConfig cfg)
		{
			var dat = new[] { cfg.Folder }
				.Concat(Path.Enumerate().Select(p => CleanFolderName(p)))
				.Concat(new[] { _id.ToString("N") + ".md" });

			return System.IO.Path.Combine(dat.ToArray());
		}

		private static string CleanFolderName(string name)
		{
			var cleaned = ANFilenameHelper.StripStringForFilename(name, '_');
			if (string.IsNullOrWhiteSpace(cleaned) || cleaned == "." || cleaned == ".." ||
			    cleaned.StartsWith(" ", StringComparison.Ordinal) || cleaned.EndsWith(" ", StringComparison.Ordinal) ||
			    cleaned.EndsWith(".", StringComparison.Ordinal) || cleaned.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
			{
				throw new IOException($"Invalid note folder name '{name}'.");
			}
			return cleaned;
		}

		public override string UniqueName => _id.ToString("B");

		public override XElement Serialize()
		{
			var data = new object[]
			{
				new XElement("ID", _id.ToString("D")),
				new XElement("Text", XHelper.ConvertToC80Base64(_text)),
				new XElement("Title", Convert.ToBase64String(Encoding.UTF8.GetBytes(_title))),
				new XElement("Tags", _tags.Select(tag => new XElement("Tag", XHelper.ConvertToC80Base64(tag)))),
				new XElement("PathRemote", _pathRemote),
				new XElement("RemoteRevision", RemoteRevision),
				new XElement("RemoteFolder", RemoteFolder.Serialize()),
				new XElement("CreationDate", XHelper.ToString(_creationDate)),
				new XElement("ModificationDate", XHelper.ToString(_modificationDate)),
				new XElement("Path", Path.Serialize()),
				new XElement("IsLocked", IsLocked),
			};

			var r = new XElement("fsnote", data);
			r.SetAttributeValue("plugin", FilesystemPlugin.Name);
			r.SetAttributeValue("pluginversion", FilesystemPlugin.Version.ToString());

			return r;
		}

		public override void Deserialize(XElement input)
		{
			using (SuppressDirtyChanges())
			{
				_id = XHelper.GetChildValueGUID(input, "ID");
				_text = XHelper.GetChildBase64String(input, "Text");
				_title = Encoding.UTF8.GetString(Convert.FromBase64String(XHelper.GetChildValueString(input, "Title")));
				_path = DirectoryPath.Deserialize(XHelper.GetChildrenOrEmpty(input, "Path", "PathComponent"));
				_tags.SynchronizeCollectionSafe(XHelper.GetChildrenOrEmpty(input, "Tags", "Tag").Select(tag => XHelper.ConvertFromC80Base64(tag.Value)));
				_pathRemote = XHelper.GetChildValueString(input, "PathRemote");
				RemoteRevision = XHelper.GetChildValue(input, "RemoteRevision", string.Empty);
				RemoteFolder = DirectoryPath.Deserialize(XHelper.GetChildrenOrEmpty(input, "RemoteFolder", "PathComponent"));
				_creationDate = XHelper.GetChildValueDateTimeOffset(input, "CreationDate");
				_modificationDate = XHelper.GetChildValueDateTimeOffset(input, "ModificationDate");
				_isLocked = XHelper.GetChildValue(input, "IsLocked", false);
			}
		}

		protected override BasicNoteImpl CreateClone()
		{
			var n = new FilesystemNote(_id, _config);

			using (n.SuppressDirtyChanges())
			{
				n._text             = _text;
				n._title            = _title;
				n._tags.SynchronizeCollectionSafe(_tags);
				n._path             = _path;
				n._pathRemote       = _pathRemote;
				n.RemoteRevision    = RemoteRevision;
				n.RemoteFolder      = RemoteFolder;
				n.LocalChangeVersion = LocalChangeVersion;
				n._creationDate     = _creationDate;
				n._modificationDate = _modificationDate;
				n._isLocked         = _isLocked;
				return n;
			}
		}

		public override void OnAfterUpload(INote clonenote)
		{
			var other = (FilesystemNote) clonenote;

			using (SuppressDirtyChanges())
			{
				_modificationDate = other.ModificationDate;
				ApplyUploadMetadata(other);
				if (!Path.EqualsWithCase(other.Path)) Path = other.Path;
			}
		}

		public void ApplyUploadMetadata(INote uploadedNote)
		{
			var other = (FilesystemNote)uploadedNote;
			_pathRemote = other.PathRemote;
			RemoteRevision = other.RemoteRevision;
			RemoteFolder = other.RemoteFolder;
		}

		public override void ApplyUpdatedData(INote clonenote)
		{
			var other = (FilesystemNote)clonenote;

			using (SuppressDirtyChanges())
			{
				_modificationDate = other.ModificationDate;
				_text             = other.Text;
				_title            = other.Title;
				_path             = other.Path;
				_pathRemote       = other.PathRemote;
				RemoteRevision    = other.RemoteRevision;
				RemoteFolder      = other.RemoteFolder;
				_isLocked         = other.IsLocked;
				_tags.SynchronizeCollectionSafe(other.Tags);
			}
		}

		public override void UpdateModificationDate(string propSource, bool clearConflictFlag)
		{
			LocalChangeVersion++;
			SetModificationDate(DateTimeOffset.Now);
			if (clearConflictFlag && IsConflictNote) IsConflictNote = false;
		}
	}
}
