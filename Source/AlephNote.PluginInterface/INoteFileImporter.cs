namespace AlephNote.PluginInterface
{
	public interface INoteFileImporter
	{
		/// <summary>
		/// Populates a new note from a recognized storage file, preserving its new identity.
		/// </summary>
		bool TryImportNoteFile(INote note, string path);
	}
}
