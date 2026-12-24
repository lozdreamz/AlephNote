using AlephNote.Common.Repository;
using AlephNote.Common.Util;
using AlephNote.PluginInterface;
using AlephNote.PluginInterface.Impl;
using AlephNote.PluginInterface.Util;
using System;
using System.Linq;
using System.Windows;

namespace AlephNote.WPF.Windows
{
	public partial class ConflictWindow : Window
	{
		private readonly NoteRepository _repo;
		private readonly INote _local;
		private readonly INote _remote;
		private readonly bool _uploadConflict;

		private ConflictWindow(NoteRepository repo, INote local, INote remote, bool uploadConflict)
		{
			InitializeComponent();

			_repo = repo;
			_local = local;
			_remote = remote;
			_uploadConflict = uploadConflict;
		}

		public static void Show(NoteRepository repo, Window owner, INote local, INote remote, bool uploadConflict = true)
		{
			var vm = new ConflictWindowViewmodel
			{
				Text1 = local.Text,
				Text2 = remote.Text,
				Title1 = local.Title,
				Title2 = remote.Title,
				Tags1 = local.Tags.OrderBy(tag => tag).ToList(),
				Tags2 = remote.Tags.OrderBy(tag => tag).ToList(),
				Path1 = local.Path.StrSerialize(),
				Path2 = remote.Path.StrSerialize(),
				Status1 = DescribeNote(local),
				Status2 = DescribeNote(remote),
			};

			var window = new ConflictWindow(repo, local, remote, uploadConflict) { DataContext = vm, Owner = owner };
			window.Show();
		}

		private static string DescribeNote(INote note)
		{
			var created = (note as BasicNoteImpl)?.CreationDateDisplay ?? note.CreationDate.ToLocalTime().ToString("yyyy-MM-dd");
			return $"Created: {created}   |   " +
			       (note.IsPinned ? "Pinned" : "Unpinned") + (note.IsLocked ? "   |   Locked" : "");
		}

		private void Button_TakeLeft_Click(object sender, RoutedEventArgs e) => Resolve(true, false);
		private void Button_TakeRight_Click(object sender, RoutedEventArgs e) => Resolve(false, false);
		private void Button_TakeLeftWithConflict_Click(object sender, RoutedEventArgs e) => Resolve(true, true);
		private void Button_TakeRightWithConflict_Click(object sender, RoutedEventArgs e) => Resolve(false, true);

		private void Resolve(bool takeLocal, bool keepOther)
		{
			try
			{
				if (_repo.ResolveManualConflict(_local, _remote, takeLocal, keepOther, _uploadConflict))
					_repo.SyncNow();
				else
					MessageBox.Show(this, "The local note changed. Synchronize again to review the latest versions.",
						"Synchronization conflict", MessageBoxButton.OK, MessageBoxImage.Information);
				Close();
			}
			catch (Exception ex)
			{
				LoggerSingleton.Inst.Error("ConflictWindow", "Error in conflict resolution", ex);
			}
		}
	}
}
