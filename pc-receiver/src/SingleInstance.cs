using System;
using System.Threading;

namespace CaptionReceiver
{
    /// <summary>
    /// 같은 프로그램을 또 실행하면 새로 켜지 말고, 이미 떠 있는 창을 앞으로 가져오게 합니다.
    /// (자동 실행으로 트레이에 떠 있는 상태에서 바로가기를 또 눌렀을 때 등.)
    /// </summary>
    public class SingleInstance : IDisposable
    {
        private readonly string name;
        private readonly Mutex mutex;
        private readonly EventWaitHandle showRequest;
        private Thread watcher;

        public SingleInstance(string name)
        {
            this.name = name;
            bool createdNew;
            mutex = new Mutex(true, "Local\\" + name + "-mutex", out createdNew);
            IsFirstInstance = createdNew;
            if (IsFirstInstance)
                showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\" + name + "-show");
        }

        /// <summary>이 실행이 처음 켜진 것이면 true. false면 이미 다른 하나가 돌고 있다는 뜻입니다.</summary>
        public bool IsFirstInstance { get; private set; }

        /// <summary>
        /// 이미 돌고 있는 인스턴스에 창을 보여 달라고 알립니다. IsFirstInstance가 false일 때(= 내가
        /// 나중에 켜진 쪽일 때) 부릅니다.
        /// </summary>
        public void NotifyExisting()
        {
            try
            {
                using (var existing = EventWaitHandle.OpenExisting("Local\\" + name + "-show")) existing.Set();
            }
            catch (Exception) { }
        }

        /// <summary>
        /// 다른 실행이 NotifyExisting을 부를 때마다 onShow를 부릅니다(별도 스레드에서 부르므로,
        /// 화면을 건드리려면 onShow 안에서 Control.BeginInvoke로 넘겨야 합니다). 딱 한 번만 부르세요.
        /// IsFirstInstance가 true일 때만 뜻이 있습니다.
        /// </summary>
        public void WatchForOthers(Action onShow)
        {
            if (!IsFirstInstance || watcher != null) return;
            watcher = new Thread(() =>
            {
                while (showRequest.WaitOne())
                {
                    try { onShow(); } catch (Exception) { }
                }
            });
            watcher.IsBackground = true;
            watcher.Start();
        }

        public void Dispose()
        {
            if (IsFirstInstance) mutex.ReleaseMutex();
            mutex.Dispose();
            if (showRequest != null) showRequest.Dispose();
        }
    }
}
