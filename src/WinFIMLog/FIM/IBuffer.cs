using System.Collections.Generic;
using System.Threading.Tasks;

namespace WinFIMLog.FIM
{
    public interface IBuffer<T>
        where T : Change
    {
        Task Add(T change);

        /// <summary>The number of changes that are not stored yet.</summary>
        public int Count();

        /// <summary>Returns the oldest changes, which stay in the buffer until they are stored.</summary>
        public List<T> Peek(int count);

        /// <summary>Removes the oldest changes after they were stored.</summary>
        public void Remove(int count);
    }
}
