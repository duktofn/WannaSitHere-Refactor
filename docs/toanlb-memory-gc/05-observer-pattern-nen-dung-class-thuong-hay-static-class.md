---
title: "Observer Pattern trong Unity: Nên thiết kế bằng Class thường hay Static Class?"
url: https://toanlb.dev/posts/observer-pattern-nen-dung-class-thuong-hay-static-class/
date: 2026-11-26
reading_time: "~13 phút đọc"
tags: [kien-truc-dependency, memory-garbage-collection]
---

# Observer Pattern trong Unity: Nên thiết kế bằng Class thường hay Static Class?

> Nguồn: https://toanlb.dev/posts/observer-pattern-nen-dung-class-thuong-hay-static-class/  
> Ngày đăng: 26 Nov, 2026 • ~13 phút đọc

Khi bắt đầu dựng khung kiến trúc cho một dự án Unity mới, hầu như đội ngũ nào cũng phải quyết định cách các hệ thống giao tiếp với nhau thông qua Observer Pattern hoặc Event Bus. Một câu hỏi thiết kế nghe tưởng chừng rất đơn giản nhưng thường xuyên gây tranh luận trong team: *Nếu thiết kế hệ thống Observer từ đầu, chúng ta nên dùng class thường (instance class) hay static class?*

Ở giai đoạn đầu làm việc với Unity, phản xạ rất tự nhiên của nhiều anh em là nghiêng về `static class`. Lý do nghe qua rất thuyết phục: nếu dùng class thường, chúng ta phải tốn công nghĩ xem khởi tạo instance ở đâu, truyền tham chiếu đó qua constructor hay [hạn chế dùng Singleton khi dự án phình to](https://toanlb.dev/posts/tai-sao-du-an-lon-han-che-dung-singleton/), rồi lại lo quản lý vòng đời của chính cái instance đó. Nếu truyền tay nhau không khéo, code sẽ rối rắm và dễ phát sinh lỗi tham chiếu. Ngược lại, `static class` cho phép gọi thẳng từ bất kỳ script nào thông qua tên lớp mà không cần khởi tạo.

Nhưng khi dự án chạy qua nhiều bản cập nhật với hàng chục màn chơi và các màn hình UI đóng mở liên tục, sự tiện lợi đó bắt đầu bộc lộ mặt trái. Thực tế là từ khóa `static` hoàn toàn không tự động làm cho hệ thống an toàn hơn. Thậm chí với Observer Pattern, một `static event` bị bỏ quên có sức phá hoại về bộ nhớ và logic âm thầm hơn nhiều so với một instance class thông thường.

---

## 1. Bản chất CLR: Vì sao Static Event dễ giữ rác bộ nhớ xuyên Scene?

Để hiểu vì sao `static class` không giúp tránh lỗi bộ nhớ như nhiều người vẫn nghĩ, cần nhìn vào cách .NET CLR lưu trữ delegate bên dưới tầng runtime.

### Cơ chế giữ tham chiếu ngược của `MulticastDelegate`

Trong C#, khi một `PlayerHudView` đăng ký lắng nghe sự kiện qua cú pháp `GlobalCombatBus.OnScoreChanged += hudView.HandleScoreChanged`, trình biên dịch tạo ra một đối tượng `Action<int>` (kế thừa `MulticastDelegate`). Bên trong delegate này có trường `_target` trỏ thẳng tới instance của `hudView` (hoặc lưu trong mảng `_invocationList` khi có nhiều subscriber).

Điều đó đồng nghĩa với một quy tắc quan trọng: **Publisher là bên nắm giữ strong reference tới Subscriber, không phải chiều ngược lại.**

```mermaid
flowchart LR
    subgraph SG_STATIC["Static Class Event Bus (Sống theo AppDomain)"]
        direction TB
        GC["GC Root (Biến Static)"] -->|"Giữ trong _invocationList"| S1["Subscriber cũ (Đã Destroy)"]
        S1 -->|"Native C++ chết, C# Shell sống"| L1["Leak Managed Heap + Dirty State"]
    end
    subgraph SG_INSTANCE["Scoped Instance Class (Gắn với Match / Screen)"]
        direction TB
        OW["Chủ sở hữu (MatchContext)"] -->|"Sở hữu trực tiếp"| BUS["Instance EventBus (IDisposable)"]
        BUS -->|"Gọi Dispose() khi hết Match"| CL["Xóa sạch _invocationList -> GC thu gom hết"]
    end
    L1 -.->|"Chuyển sang Scoped Bus"| OW
```

### Ba hệ quả khi biến `static event` sống quá lâu

1. **Managed Shell bị giữ sống dù GameObject đã `Destroy`:** Giả sử một `EnemyMarkerUI` trong Scene màn 1 đăng ký vào một `static event`, nhưng khi chuyển sang Scene màn 2 hoặc hủy đối tượng đó, lập trình viên quên gọi `-=`. Lúc này, phần C++ Native của `EnemyMarkerUI` đã bị hủy, khiến phép so sánh `marker == null` trả về `true`. Tuy nhiên, vì `static event` gắn trực tiếp vào GC Root toàn cục, C# Garbage Collector bị chặn không thể thu hồi vỏ bọc Managed Shell của `EnemyMarkerUI` cùng toàn bộ dữ liệu mà nó đang giữ. Tệ hơn nữa, lần sau khi event được phát ra ở màn 2, hàm callback vẫn chạy và chạm vào con trỏ C++ đã chết, làm nổ ra lỗi `MissingReferenceException`.
2. **Bẫy không tự reset khi tắt Domain Reload trong Unity Editor:** Khi bật `Enter Play Mode Options` và tắt `Reload Domain` để vào Play Mode nhanh hơn, CLR AppDomain không được khởi tạo lại giữa các lần bấm Play. Mọi biến `static event` vẫn giữ nguyên danh sách subscriber từ lần chạy thử trước đó nếu không gắn hàm dọn dẹp bằng `[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]`.
3. **Khó cô lập khi chạy Unit Test song song:** Nếu mọi hệ thống cùng bắn và nghe trên một `static class` duy nhất, bài test A chưa dọn sạch subscriber sẽ làm nhiễm bẩn dữ liệu sang bài test B, biến việc chạy test song song thành một cơn đau đầu liên miên.

---

## 2. Câu hỏi đúng: Không phải Static hay Instance, mà là Scope và Ownership

Khi đã hiểu cơ chế bên dưới, bài toán thiết kế không còn là chọn `static` vì nó tiện hay chọn `instance` vì nghe có vẻ chuẩn kiến trúc hơn. Việc lựa chọn phụ thuộc hoàn toàn vào câu hỏi: **Sự kiện này thuộc scope nào, và ai nắm ownership đối với vòng đời của nó?**

Để tránh tình trạng [đánh đổi giữa Decoupling và Traceability khi chọn Event hay Message Bus](https://toanlb.dev/posts/decoupling-va-traceability-event-di-message-bus/) bị lệch hướng, chúng ta có thể phân định rạch ròi qua sơ đồ quyết định dưới đây:

```mermaid
flowchart TD
    Start["Thiết kế một kênh sự kiện Observer mới"] --> Q1{"Event có sống trọn vòng đời App không?"}
    Q1 -->|"Có (Analytics, Auth, App Focus, Audio Mute)"| Q2{"Có cần nhiều instance hoặc Mock test độc lập?"}
    Q2 -->|"Không cần nhiều instance"| A1["Static Class có kiểm soát<br/>Kèm reset bằng SubsystemRegistration"]
    Q2 -->|"Cần DI / Mock / Tách nhiều bản"| A2["Instance Class ở cấp Application Root<br/>Truyền qua Service / Constructor"]
    Q1 -->|"Không (Gắn với Match, Scene, UI Screen)"| A3["Instance Class (IDisposable Scope)<br/>Chủ sở hữu tạo và gọi Dispose() khi kết thúc"]
```

### Khi nào `static class` là lựa chọn hợp lý?

Một `static` Event Hub hoàn toàn có chỗ đứng nếu nó thỏa mãn ba điều kiện:

- Sự kiện thực sự mang tính toàn cục (Application-wide): ví dụ thông báo mất kết nối mạng, sự kiện thay đổi cài đặt âm thanh toàn game, hoặc tín hiệu gửi log Analytics.
- Không gắn với trạng thái riêng lẻ của từng màn chơi hay phiên đấu.
- Được kiểm soát chặt chẽ danh sách kênh sự kiện (typed channels) để không biến thành một “thùng rác global” nơi hệ thống nào cũng ném sự kiện vào, và luôn có cơ chế reset state khi tắt Domain Reload.

### Khi nào nên dùng `Instance Class` (Scoped Event Bus)?

Bất kỳ sự kiện nào chỉ có ý nghĩa trong một phiên đấu (Match Session), một màn chơi (Scene), hoặc một cụm màn hình UI (ví dụ cập nhật máu nhân vật, nhặt vật phẩm, hoàn thành nhiệm vụ trong màn, hay giải quyết [bài toán Late Join trong Observer Pattern](https://toanlb.dev/posts/late-join-trong-observer-khi-event-la-chua-du/)) đều nên dùng **Instance Class** gắn với `IDisposable`:

- **Ownership tường minh:** Biết chính xác đối tượng nào khởi tạo nó (ví dụ `MatchSessionContext`).
- **Cleanup tập trung (Safety Net):** Khi trận đấu kết thúc hoặc chuyển Scene, chủ sở hữu chỉ cần gọi `matchBus.Dispose()`. Toàn bộ danh sách `_listeners` bên trong bị xóa sạch ngay lập tức. Ngay cả khi một UI widget con lỡ quên hủy đăng ký ở `OnDestroy()`, nó vẫn được giải phóng hoàn toàn khỏi publisher để GC thu gom sạch sẽ.

---

## 3. Hiện thực hóa Scoped Instance Bus vs Static Hub và kiểm chứng GC bằng NUnit

Hãy đặt bài toán vào một dự án game *Arena Roguelike* trên mobile có nhịp chuyển màn liên tục từ Sảnh chính vào các trận đấu 3 phút, sau đó quay ra Sảnh nâng cấp. Hệ thống Analytics toàn game cần phát tín hiệu xuyên suốt vòng đời ứng dụng, trong khi hệ thống sự kiện trong trận đấu (nhận sát thương, hạ quái, kết thúc wave) chỉ tồn tại đúng trong phạm vi từng trận đấu.

Để minh họa rõ cách phân tách hai phạm vi này mà vẫn kiểm chứng được khả năng dọn dẹp bộ nhớ bằng unit test tự động, mình xây dựng các kiểu C# thuần sau đây:

1. **`EnemyDefeatedEvent`:** Struct payload tự đặt đại diện cho dữ liệu sự kiện khi hạ một quái vật trong trận đấu.
2. **`SubscriptionToken`:** Lớp triển khai `IDisposable` đóng vai trò biên nhận đăng ký sự kiện, đảm bảo thao tác hủy đăng ký là an toàn và có thể gọi lặp lại (idempotent) nhiều lần mà không gây lỗi. Lưu ý trong thực tế cần giữ `SubscriptionToken` ngay trên chính đối tượng subscriber (hoặc vòng đời ngắn hơn subscriber), tránh lưu giữ ở một container sống lâu hơn subscriber mà quên gọi `Dispose()`.
3. **`ScopedEventBus<TPayload>`:** Instance class triển khai `IDisposable` dành cho phạm vi Match / Screen, dùng `_dispatchBuffer` tái sử dụng để đạt 0 GC Alloc trên luồng `Publish` thông thường. Khi chủ sở hữu gọi `Dispose()`, toàn bộ danh sách listener bị xóa sạch, cắt đứt strong reference tới mọi subscriber và chặn mọi lệnh `Subscribe` / `Publish` sau khi đã hủy bằng `ObjectDisposedException`.
4. **`GlobalAppEventHub`:** Một `static class` có kiểm soát dùng riêng cho phạm vi Application-wide (như sự kiện Analytics), tích hợp thuộc tính `[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]` qua hàm `ResetOnSubsystemRegistration` để tránh giữ rác subscriber khi tắt Domain Reload trong Unity Editor.

Dưới đây là phần cài đặt đầy đủ và bộ unit test NUnit (bao gồm bài test dùng `WeakReference` xác minh subscriber bị giữ sống trước khi bus đóng và thực sự được GC thu gom sau khi bus bị `Dispose()`):

```csharp
using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

public readonly struct EnemyDefeatedEvent
{
    public int EnemyId { get; }
    public int ScoreReward { get; }

    public EnemyDefeatedEvent(int enemyId, int scoreReward)
    {
        EnemyId = enemyId;
        ScoreReward = scoreReward;
    }
}

/// <summary>
/// Tay cầm hủy đăng ký sự kiện an toàn (idempotent), có thể Dispose nhiều lần mà không văng lỗi.
/// </summary>
public sealed class SubscriptionToken : IDisposable
{
    private Action _unsubscribeAction;
    private bool _isDisposed;

    public static readonly IDisposable Empty = new SubscriptionToken();

    private SubscriptionToken()
    {
        _isDisposed = true;
    }

    public SubscriptionToken(Action unsubscribeAction)
    {
        _unsubscribeAction = unsubscribeAction ?? throw new ArgumentNullException(nameof(unsubscribeAction));
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        Action action = _unsubscribeAction;
        _unsubscribeAction = null;
        action?.Invoke();
    }
}

/// <summary>
/// Event Bus dạng Instance Class có vòng đời gắn chặt với một Scope cụ thể (Match, Scene, UI Screen).
/// Tái sử dụng _dispatchBuffer để tránh cấp phát rác GC trên hot path khi Publish().
/// </summary>
public sealed class ScopedEventBus<TPayload> : IDisposable
{
    private readonly List<Action<TPayload>> _listeners = new List<Action<TPayload>>();
    private readonly List<Action<TPayload>> _dispatchBuffer = new List<Action<TPayload>>();
    private bool _isDispatching;
    private bool _isDisposed;

    public bool IsDisposed => _isDisposed;
    public int SubscriberCount => _listeners.Count;

    public IDisposable Subscribe(Action<TPayload> handler)
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(ScopedEventBus<TPayload>));
        }

        if (handler == null)
        {
            throw new ArgumentNullException(nameof(handler));
        }

        // Nếu handler đã đăng ký rồi thì trả về Empty token để không làm mất đăng ký gốc khi token thừa bị Dispose
        if (_listeners.Contains(handler))
        {
            return SubscriptionToken.Empty;
        }

        _listeners.Add(handler);
        return new SubscriptionToken(() => Unsubscribe(handler));
    }

    public void Publish(TPayload payload)
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(ScopedEventBus<TPayload>));
        }

        if (_listeners.Count == 0)
        {
            return;
        }

        // Nếu bị gọi lồng nhau ngay trong một callback (re-entrant), dùng bản sao cục bộ để không đụng _dispatchBuffer
        if (_isDispatching)
        {
            var nestedSnapshot = _listeners.ToArray();
            for (int i = 0; i < nestedSnapshot.Length; i++)
            {
                if (_isDisposed) break;
                nestedSnapshot[i]?.Invoke(payload);
            }
            return;
        }

        _isDispatching = true;
        _dispatchBuffer.Clear();
        for (int i = 0; i < _listeners.Count; i++)
        {
            _dispatchBuffer.Add(_listeners[i]);
        }

        try
        {
            for (int i = 0; i < _dispatchBuffer.Count; i++)
            {
                if (_isDisposed)
                {
                    break;
                }

                _dispatchBuffer[i]?.Invoke(payload);
            }
        }
        finally
        {
            // Xóa sạch buffer ngay sau khi phát xong để không giữ strong reference ngầm
            _dispatchBuffer.Clear();
            _isDispatching = false;
        }
    }

    private void Unsubscribe(Action<TPayload> handler)
    {
        if (_isDisposed || handler == null)
        {
            return;
        }

        _listeners.Remove(handler);
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        // Cắt đứt hoàn toàn mọi strong reference từ Publisher tới Subscriber
        _listeners.Clear();
        _dispatchBuffer.Clear();
    }
}

/// <summary>
/// Static Event Hub có kiểm soát dùng riêng cho các sự kiện Application-wide.
/// Bắt buộc có bước reset tại SubsystemRegistration để an toàn khi tắt Domain Reload.
/// </summary>
public static class GlobalAppEventHub
{
    public static event Action<string> OnAnalyticsMilestoneReached;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    public static void ResetOnSubsystemRegistration()
    {
        OnAnalyticsMilestoneReached = null;
    }

    public static void EmitAnalyticsMilestone(string milestoneId)
    {
        if (string.IsNullOrWhiteSpace(milestoneId))
        {
            throw new ArgumentException("Mã milestone không được để trống.", nameof(milestoneId));
        }

        OnAnalyticsMilestoneReached?.Invoke(milestoneId);
    }
}

[TestFixture]
public sealed class ObserverLifecycleTests
{
    private sealed class DummyArenaSubscriber
    {
        public int AccumulatedScore { get; private set; }

        public void OnEnemyDefeated(EnemyDefeatedEvent evt)
        {
            AccumulatedScore += evt.ScoreReward;
        }
    }

    [TearDown]
    public void CleanupStaticHub()
    {
        GlobalAppEventHub.ResetOnSubsystemRegistration();
    }

    [Test]
    public void ScopedEventBus_WhenDisposed_ReleasesSubscriberForGarbageCollection()
    {
        var matchBus = new ScopedEventBus<EnemyDefeatedEvent>();
        WeakReference CreateAndSubscribeWithoutManualUnsubscribe()
        {
            var subscriber = new DummyArenaSubscriber();
            // Chủ đích KHÔNG giữ lại SubscriptionToken để giả lập trường hợp dev quên hủy đăng ký
            _ = matchBus.Subscribe(subscriber.OnEnemyDefeated);
            matchBus.Publish(new EnemyDefeatedEvent(101, 50));
            Assert.AreEqual(50, subscriber.AccumulatedScore);
            return new WeakReference(subscriber);
        }

        WeakReference weakRef = CreateAndSubscribeWithoutManualUnsubscribe();

        // Trước khi Dispose bus, bus vẫn giữ strong reference nên subscriber còn sống dù đã chạy GC
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.AreEqual(1, matchBus.SubscriberCount);
        Assert.IsTrue(weakRef.IsAlive);
        GC.KeepAlive(matchBus);

        // Khi chủ sở hữu Match kết thúc và gọi Dispose(), bus cắt toàn bộ reference
        matchBus.Dispose();
        Assert.IsTrue(matchBus.IsDisposed);
        Assert.AreEqual(0, matchBus.SubscriberCount);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // Chứng minh subscriber đã được giải phóng hoàn toàn dù quên tự unsubscribe
        Assert.IsFalse(weakRef.IsAlive);
    }

    [Test]
    public void ScopedEventBus_IsolatesConcurrentContexts_AndHandlesDuplicateSubscribeSafely()
    {
        using var matchABus = new ScopedEventBus<EnemyDefeatedEvent>();
        using var matchBBus = new ScopedEventBus<EnemyDefeatedEvent>();

        var subA = new DummyArenaSubscriber();
        var subB = new DummyArenaSubscriber();

        IDisposable tokenA = matchABus.Subscribe(subA.OnEnemyDefeated);
        IDisposable duplicateTokenA = matchABus.Subscribe(subA.OnEnemyDefeated);
        using IDisposable tokenB = matchBBus.Subscribe(subB.OnEnemyDefeated);

        // Đăng ký trùng lặp trả về Empty token, khi Dispose không làm mất đăng ký gốc của subA
        Assert.AreEqual(1, matchABus.SubscriberCount);
        duplicateTokenA.Dispose();
        Assert.AreEqual(1, matchABus.SubscriberCount);

        matchABus.Publish(new EnemyDefeatedEvent(1, 100));
        Assert.AreEqual(100, subA.AccumulatedScore);
        Assert.AreEqual(0, subB.AccumulatedScore); // Match B hoàn toàn cô lập với Match A

        // Gọi Dispose() nhiều lần trên tokenA vẫn an toàn tuyệt đối (idempotent)
        tokenA.Dispose();
        tokenA.Dispose();
        Assert.AreEqual(0, matchABus.SubscriberCount);
        Assert.AreEqual(1, matchBBus.SubscriberCount);

        matchABus.Publish(new EnemyDefeatedEvent(2, 200));
        Assert.AreEqual(100, subA.AccumulatedScore);
    }

    [Test]
    public void ScopedEventBus_AfterDispose_ThrowsObjectDisposedExceptionOnSubscribeOrPublish()
    {
        var bus = new ScopedEventBus<EnemyDefeatedEvent>();
        var sub = new DummyArenaSubscriber();
        IDisposable token = bus.Subscribe(sub.OnEnemyDefeated);

        bus.Dispose();

        // Token vẫn có thể Dispose an toàn sau khi bus đã đóng
        Assert.DoesNotThrow(() => token.Dispose());
        Assert.Throws<ObjectDisposedException>(() => bus.Subscribe(sub.OnEnemyDefeated));
        Assert.Throws<ObjectDisposedException>(() => bus.Publish(new EnemyDefeatedEvent(3, 10)));
    }

    [Test]
    public void GlobalAppEventHub_WhenResetOnSubsystemRegistration_ClearsStaleSubscribers()
    {
        int callCount = 0;
        GlobalAppEventHub.OnAnalyticsMilestoneReached += _ => callCount++;

        GlobalAppEventHub.EmitAnalyticsMilestone("tutorial_completed");
        Assert.AreEqual(1, callCount);

        // Giả lập Unity tắt Domain Reload giữa 2 phiên Play Mode
        GlobalAppEventHub.ResetOnSubsystemRegistration();

        GlobalAppEventHub.EmitAnalyticsMilestone("chapter_1_clear");
        Assert.AreEqual(1, callCount); // Không bị gọi lại vào subscriber cũ
    }
}
```

---

## 4. Bảng so sánh đánh đổi: Static Class vs Instance Class trong Observer Pattern

Không có lựa chọn nào là đúng tuyệt đối cho mọi dự án. Việc chọn `static class` hay `instance class` cần đặt lên bàn cân theo bốn khía cạnh vận hành thực tế dưới đây:

| Tiêu chí đánh đổi | Static Class / Static Event Hub | Instance Class (Scoped Event Bus) |
| --- | --- | --- |
| **Cách truy cập & Chi phí thiết lập** | Rất tiện: Gọi thẳng qua tên lớp ở mọi nơi, không cần khởi tạo hay truyền tham chiếu | Cần xác định nơi khởi tạo và truyền tham chiếu qua Constructor, Context hoặc DI |
| **Quản lý Scope & Ownership** | Không có khái niệm Scope tự nhiên: Mọi nơi đều truy cập được, dễ thành bãi rác global | Rõ ràng tuyệt đối: Mỗi Match, Scene hoặc UI Screen sở hữu instance riêng biệt |
| **Rủi ro Memory Leak từ GC Root** | Cao: Quên `-=` khiến `static` GC Root giữ sống subscriber xuyên Scene | Thấp hơn: Chủ sở hữu gọi `Dispose()` sẽ xóa sạch mọi listener còn sót cùng lúc |
| **Hỗ trợ tắt Domain Reload (Unity Editor)** | Nguy cơ cao bị kẹt subscriber cũ nếu quên `[RuntimeInitializeOnLoadMethod]` | Tự sạch hoàn toàn vì instance được tạo mới theo vòng đời Scene / Session |
| **Khả năng cô lập & Unit Test song song** | Khó cô lập, test trước dễ làm bẩn state của test sau nếu quên dọn dẹp | Dễ cô lập và mock, có thể chạy hàng trăm test song song không đụng chạm nhau |
| **Phạm vi phù hợp nhất** | Global notifications, Analytics, System settings ít thay đổi xuyên suốt app | Gameplay combat, Match session, UI popup flow, hệ thống cần đa context |

---

## 5. Đúc kết kinh nghiệm khi thiết kế hệ thống sự kiện

Từ những lỗi rò rỉ bộ nhớ xuyên Scene và xung đột dữ liệu khi tắt Domain Reload trong quá trình phát triển game Unity, có ba nguyên tắc giúp đội ngũ giữ hệ thống Observer gọn gàng về lâu dài:

1. **Đừng chọn `static` vì lười truyền dependency, và đừng chọn `instance` chỉ vì trào lưu:** Hãy đặt câu hỏi đầu tiên về vòng đời của sự kiện. Nếu sự kiện đó chỉ sống trong một trận đấu hoặc một màn hình UI, nó xứng đáng có một `instance` riêng với chủ sở hữu rõ ràng.
2. **Thiết kế cơ chế dọn dẹp tập trung thay vì chỉ tin vào kỷ luật cá nhân:** Ai cũng biết phải gọi `-=` trong `OnDestroy()`, nhưng trong dự án hàng chục nghìn dòng code và nhiều người cùng sửa, việc quên một dòng hủy đăng ký sớm muộn cũng xảy ra. Việc bọc event trong `IDisposable` theo Scope giúp dọn dẹp toàn bộ danh sách listener ngay tại điểm đóng vòng đời.
3. **Luôn cài đặt chốt chặn reset cho mọi biến `static event`:** Bất kỳ kênh sự kiện nào đặt ở mức `static` đều cần đi kèm hàm dọn dẹp gắn `[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]` để bảo vệ quy trình test nhanh trên Unity Editor khi tắt Domain Reload.
