using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Navigation;
using MSHC;

namespace AlephNote.WPF.Windows
{
	public partial class AboutWindow 
	{
		public AboutWindow()
		{
			InitializeComponent();

			DataContext = new AboutWindowViewmodel();
		}

		private void RepositoryLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
		{
			Process.Start(e.Uri.AbsoluteUri);
			e.Handled = true;
		}

		private void Hyperlink_Clicked(object sender, MouseButtonEventArgs e)
		{
			Process.Start(((FrameworkElement) sender).Tag.ToString());
		}
	}
}
