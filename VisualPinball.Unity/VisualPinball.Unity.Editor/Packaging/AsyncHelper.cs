// from: https://social.msdn.microsoft.com/Forums/en-US/163ef755-ff7b-4ea5-b226-bbe8ef5f4796/is-there-a-pattern-for-calling-an-async-method-synchronously?forum=async
// via: https://github.com/atteneder/glTFast/blob/openupm/Editor/Scripts/AsyncHelpers.cs

using System;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace VisualPinball.Unity.Editor
{
	internal static class AsyncHelper
	{
		/// <summary>
		/// Executes an async Task&lt;T&gt; method which has a void return value synchronously
		/// </summary>
		/// <param name="task">Task&lt;T&gt; method to execute</param>
		public static void RunSync(Func<Task> task)
		{
			var oldContext = SynchronizationContext.Current;
			var sync = new ExclusiveSynchronizationContext();
			SynchronizationContext.SetSynchronizationContext(sync);
			// ReSharper disable once AsyncVoidLambda
			sync.Post(async _ =>
			{
				try
				{
					await task();
				}
				catch (Exception e)
				{
					sync.InnerException = e;
					throw;
				}
				finally
				{
					sync.EndMessageLoop();
				}
			}, null);
			// a failed task throws out of the loop: the caller's context comes back either way, or its later awaits
			// would be posted to this loop, which nothing runs anymore
			try {
				sync.BeginMessageLoop();
			} finally {
				SynchronizationContext.SetSynchronizationContext(oldContext);
			}
		}

		/// <summary>
		/// Executes an async Task&lt;T&gt; method which has a T return type synchronously
		/// </summary>
		/// <typeparam name="T">Return Type</typeparam>
		/// <param name="task">Task&lt;T&gt; method to execute</param>
		/// <returns></returns>
		public static T RunSync<T>(Func<Task<T>> task)
		{
			var oldContext = SynchronizationContext.Current;
			var sync = new ExclusiveSynchronizationContext();
			SynchronizationContext.SetSynchronizationContext(sync);
			T ret = default(T);

			// ReSharper disable once AsyncVoidLambda
			sync.Post(async _ =>
			{
				try
				{
					ret = await task();
				}
				catch (Exception e)
				{
					sync.InnerException = e;
					throw;
				}
				finally
				{
					sync.EndMessageLoop();
				}
			}, null);
			try {
				sync.BeginMessageLoop();
			} finally {
				SynchronizationContext.SetSynchronizationContext(oldContext);
			}
			return ret;
		}

		private class ExclusiveSynchronizationContext : SynchronizationContext
		{
			private bool m_Done;
			public Exception InnerException { get; set; }
			private readonly AutoResetEvent m_WorkItemsWaiting = new AutoResetEvent(false);

			private readonly Queue<Tuple<SendOrPostCallback, object>> m_Items =
				new Queue<Tuple<SendOrPostCallback, object>>();

			public override void Send(SendOrPostCallback d, object state)
			{
				throw new NotSupportedException("We cannot send to our same thread");
			}

			public override void Post(SendOrPostCallback d, object state)
			{
				lock (m_Items)
				{
					m_Items.Enqueue(Tuple.Create(d, state));
				}

				m_WorkItemsWaiting.Set();
			}

			public void EndMessageLoop()
			{
				Post(_ => m_Done = true, null);
			}

			public void BeginMessageLoop()
			{
				while (!m_Done)
				{
					Tuple<SendOrPostCallback, object> task = null;
					lock (m_Items)
					{
						if (m_Items.Count > 0)
						{
							task = m_Items.Dequeue();
						}
					}

					if (task != null)
					{
						task.Item1(task.Item2);
						if (InnerException != null) // the method threw an exception
						{
							throw new AggregateException("AsyncHelpers.Run method threw an exception.", InnerException);
						}
					}
					else
					{
						m_WorkItemsWaiting.WaitOne();
					}
				}
			}

			public override SynchronizationContext CreateCopy()
			{
				return this;
			}
		}
	}
}
