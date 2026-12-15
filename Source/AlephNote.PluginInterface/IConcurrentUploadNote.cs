namespace AlephNote.PluginInterface
{
	/// <summary>
	/// Supports acknowledging an upload while preserving changes made after its snapshot.
	/// </summary>
	public interface IConcurrentUploadNote
	{
		long LocalChangeVersion { get; }

		void ApplyUploadMetadata(INote uploadedNote);
	}
}
