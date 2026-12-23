using System;

namespace CodexECS
{
    public class EcsException : Exception
    {
        public EcsException(string msg) : base(msg) { }
    }
}