namespace AlephNote.PluginInterface
{
	/// <summary>
	/// Storage metadata retained when a note is copied without its remote identity.
	/// </summary>
	public interface IStoredNoteMetadata
	{
		void CopyStorageMetadataFrom(INote source);
	}
}
