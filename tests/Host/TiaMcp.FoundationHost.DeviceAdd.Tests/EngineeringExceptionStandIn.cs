namespace Siemens.Engineering
{
    // Openness keeps the reason of a refused call in the message, in its detail data or in the inner exception.
    public class ExceptionMessageData {public string Text=""; public string DetailText="";}
    public class EngineeringException(string message, Exception? inner = null) : Exception(message, inner)
    {
        public ExceptionMessageData MessageData=new(){Text=message}; public List<ExceptionMessageData> DetailMessageData=new();
    }
}
