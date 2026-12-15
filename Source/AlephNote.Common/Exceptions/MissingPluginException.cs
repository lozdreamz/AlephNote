using System;

namespace AlephNote.Common.Exceptions
{
	public class MissingPluginException : Exception
	{
		public MissingPluginException(Guid pluginID) : base($"The note provider {pluginID:B} is unavailable.")
		{
		}
	}
}
