using AlephNote.PluginInterface;
using System;
using System.Collections.Generic;
using System.Xml.Linq;
using AlephNote.PluginInterface.Objects;
using AlephNote.PluginInterface.Objects.AXML;
using AlephNote.PluginInterface.Util;

namespace AlephNote.Plugins.Filesystem
{
	public class FilesystemConfig : IRemoteStorageConfiguration
	{
		private const int ID_FOLDER      = 6454;
		private const int ID_SEARCHDEPTH = 6457;

		public string Folder   = string.Empty;
		public int SearchDepth = 8;

		public XElement Serialize(AXMLSerializationSettings opt)
		{
			var data = new object[]
			{
				new XElement("Folder", Folder),
				new XElement("SearchDepth", SearchDepth),
			};

			var r = new XElement("config", data);
			r.SetAttributeValue("plugin", FilesystemPlugin.Name);
			r.SetAttributeValue("pluginversion", FilesystemPlugin.Version.ToString());
			return r;
		}

		public void Deserialize(XElement input, AXMLSerializationSettings opt)
		{
			if (input.Name.LocalName != "config") throw new Exception("LocalName != 'config'");

			Folder      = XHelper.GetChildValue(input, "Folder",      string.Empty);
			SearchDepth = XHelper.GetChildValue(input, "SearchDepth", 8);
		}

		public IEnumerable<DynamicSettingValue> ListProperties()
		{
			yield return DynamicSettingValue.CreateFolderChooser(ID_FOLDER, "Folder", Folder);
			yield return DynamicSettingValue.CreateNumberChooser(ID_SEARCHDEPTH, "Max search depth", SearchDepth, FilesystemPlugin.MIN_SEARCH_DEPTH, FilesystemPlugin.MAX_SEARCH_DEPTH, "SearchDepth");
		}

		public void SetProperty(int id, string value)
		{
			if (id == ID_FOLDER) Folder = value;
		}

		public void SetProperty(int id, int value)
		{
			if (id == ID_SEARCHDEPTH) SearchDepth = value;
		}

		public void SetProperty(int id, bool value)
		{
			throw new ArgumentException();
		}

		public void SetEnumProperty(int id, object value, Type valueType)
		{
			throw new NotSupportedException();
		}

		public bool IsEqual(IRemoteStorageConfiguration iother)
		{
			var other = iother as FilesystemConfig;
			if (other == null) return false;

			if (this.Folder      != other.Folder)      return false;
			if (this.SearchDepth != other.SearchDepth) return false;

			return true;
		}

		public IRemoteStorageConfiguration Clone()
		{
			return new FilesystemConfig
			{
				Folder = this.Folder,
				SearchDepth = this.SearchDepth,
			};
		}

		public string GetDisplayIdentifier()
		{
			return Folder;
		}
	}
}
