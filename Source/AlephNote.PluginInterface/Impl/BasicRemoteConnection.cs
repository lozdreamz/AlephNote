using System;
using System.Collections.Generic;

namespace AlephNote.PluginInterface.Impl
{
	public abstract class BasicRemoteConnection : IRemoteStorageConnection
	{
		public abstract void StartSync(IRemoteStorageSyncPersistance data, List<INote> localnotes, List<INote> localdeletednotes);
		public abstract void FinishSync(out bool immediateResync);

		public abstract bool NeedsUpload(INote note);
		public abstract bool NeedsDownload(INote note);

		public abstract List<string> ListMissingNotes(List<INote> localnotes);

		public abstract RemoteUploadResult UploadNoteToRemote(ref INote note, out INote conflict, out bool keepNoteRemoteDirtyWithConflict, ConflictResolutionStrategy strategy);
		public abstract RemoteDownloadResult UpdateNoteFromRemote(INote note);
		public abstract INote DownloadNote(string id, out bool success);
		public abstract void DeleteNote(INote note);

		public virtual void OnAfterSyncError(INoteRepository repo, Exception e)
        {
			// Do nothing
        }
	}
}
