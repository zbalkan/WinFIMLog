using System.Collections.Generic;
using System.Threading.Tasks;

namespace WinFIMLog.FIM
{
    public interface IBuffer<T>
        where T : Change
    {
        Task Add(T change);

        public int Count();

        /// <summary>Puts a batch that could not be stored back in front of all other changes.</summary>
        public void Return(IReadOnlyList<T> batch);

        /// <summary>Removes and returns the oldest changes.</summary>
        public List<T> Take(int count);
    }
}
