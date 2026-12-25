---
title: "Nếu Pool liên tục phình to: Giải quyết bài toán Pool Bloat và neo giữ bộ nhớ đỉnh thế nào?"
url: https://toanlb.dev/posts/neu-pool-lien-tuc-phinh-to-giai-quyet-bai-toan-pool-bloat-the-nao/
date: 2026-10-31
reading_time: "~15 phút đọc"
tags: [memory-garbage-collection]
---

# Nếu Pool liên tục phình to: Giải quyết bài toán Pool Bloat và neo giữ bộ nhớ đỉnh thế nào?

> Nguồn: https://toanlb.dev/posts/neu-pool-lien-tuc-phinh-to-giai-quyet-bai-toan-pool-bloat-the-nao/  
> Ngày đăng: 31 Oct, 2026 • ~15 phút đọc

Trong các dự án game có mật độ tương tác cao như thể loại Roguelike Swarm, Bullet-hell hay ARPG chặt chém trên di động, việc áp dụng [Object Pool](https://toanlb.dev/posts/instantiate-va-destroy-thuc-su-ton-o-dau-native-cpu-hay-gc/) gần như là lựa chọn mặc định để triệt tiêu chi phí cấp phát và giải phóng đối tượng liên tục trong vòng lặp game.

Tuy nhiên, có một bài toán hóc búa phát sinh khi gameplay xuất hiện các đợt đột biến (Burst Load): trong điều kiện bình thường, màn chơi chỉ duy trì khoảng 50 đến 80 viên đạn và 20 con quái vật. Nhưng khi người chơi kích hoạt chiêu cuối diện rộng hoặc nhặt buff bão đạn x10 tốc bắn, số lượng vật thể trên màn hình vọt lên 1.000 viên đạn và hàng trăm mảnh vỡ va chạm chỉ trong vòng 3 đến 5 giây.

Để phục vụ đợt cao điểm đó, hệ thống Object Pool tự động nở rộng (grow) lên 1.000 instance. Khi đợt bão đạn qua đi, nhịp độ game quay về mức bình thường. Lúc này, hơn 900 instance dư thừa quay trở về nằm nhàn rỗi trong kho chứa. Nhưng thay vì giải phóng tài nguyên, toàn bộ lượng đối tượng đó tiếp tục neo giữ dung lượng RAM ở mức kỷ lục suốt phần còn lại của màn chơi. Hiện tượng này được gọi là **Pool Bloat (Phình to bể chứa)**, và hệ quả kỹ thuật trực tiếp của nó là **Peak Memory Retention (Neo giữ bộ nhớ ở mức đỉnh)**.

Nếu cố gắng dọn dẹp bằng cách duyệt vòng lặp để hủy hàng trăm đối tượng cùng một lúc, game sẽ lập tức bị khựng hình (lag spike) nghiêm trọng. Còn nếu mặc kệ không xử lý, ứng dụng sẽ bị hệ điều hành di động đóng đột ngột vì tràn bộ nhớ.

Bài viết này cùng anh em mổ xẻ bản chất bộ nhớ Native bên dưới của Pool Bloat và thiết lập 4 chiến lược kiểm soát kích thước bể chứa linh hoạt, giúp game tự co giãn mượt mà ở 60 FPS.

---

## 1. Bản chất bên dưới của Pool Bloat: Tảng băng chìm Native C++ Memory

Rất nhiều anh em khi nghĩ về Object Pool thường chỉ hình dung đến chi phí bộ nhớ trên C# [Managed Heap](https://toanlb.dev/posts/tai-sao-gc-da-thu-gom-nhung-ram-khong-giam-heap-fragmentation/): một instance class chứa vài biến số int, float và tham chiếu component. Với góc nhìn đó, 1.000 object nhàn rỗi nằm trong `List<T>` hay `Queue<T>` dường như chỉ tốn vài chục kilobyte bộ nhớ C#.

Nhưng trên thực tế, chi phí thực sự của một `GameObject` nằm ở tầng **Native C++ Engine**:

```mermaid
flowchart LR
    subgraph MANAGED["1. Managed Heap C# (Rất nhỏ)"]
        direction TB
        M1["GameObject Shell (~56 bytes)"]
        M2["MonoBehaviour Reference"]
        M3["Queue Pool Table"]
        M1 --> M2 --> M3
    end

    subgraph NATIVE["2. Native C++ Engine (Tảng băng chìm)"]
        direction TB
        N1["Transform Hierarchy & Matrix Buffer"]
        N2["Mesh & SkinnedMesh Bones Cache"]
        N3["PhysX Broadphase Colliders Tree"]
        N1 --> N2 --> N3
    end

    MANAGED -->|"Gắn chặt tham chiếu Native"| NATIVE
```

Khi một GameObject nằm trong Scene (dù đang ở trạng thái `SetActive(false)`):

- **Cây phân cấp Transform:** Mỗi Transform đăng ký một node trong hệ thống phân cấp C++ nội bộ của Unity, duy trì các ma trận không gian (Local/World Matrix) và lắng nghe tín hiệu thay đổi vị trí.
- **Bộ nhớ đệm Render:** Dữ liệu đỉnh (Vertex Buffer), chỉ mục (Index Buffer), các ma trận xương của `SkinnedMeshRenderer` và các bản sao vật liệu (Material instances) vẫn nằm nguyên trên RAM hệ thống và VRAM của GPU.
- **Cấu trúc dữ liệu vật lý (PhysX BVH):** Mỗi khối Collider và Rigidbody, dù đã ngủ đông hoặc tắt kích hoạt, vẫn là các cấu trúc dữ liệu C++ chiếm chỗ trong bảng quản lý của Engine vật lý.

### Tại sao Peak Memory Retention trên Mobile lại nguy hiểm?

Trên các hệ điều hành máy tính (Windows, macOS), khi ứng dụng sử dụng nhiều RAM, hệ điều hành có thể đẩy một phần trang bộ nhớ ít dùng xuống ổ cứng (Pagefile / Swap space).

Tuy nhiên, trên các hệ điều hành di động như **Android và iOS, bộ nhớ ảo truyền thống (Virtual Memory Swap) hoàn toàn không được hỗ trợ cho không gian ứng dụng**:

1. **Resident Set Size (RSS):** Hệ điều hành giám sát chặt chẽ lượng RAM vật lý thực tế mà tiến trình game đang chiếm giữ.
2. **Ngưỡng cảnh báo và xử lý:** Khi một đợt bùng nổ combat đẩy RAM từ 600MB lên 1.2GB, dù combat đã kết thúc và 900 object nằm im, tiến trình vẫn chiếm dụng 1.2GB trong Resident Set.
3. **Cơ chế cưỡng chế tắt ứng dụng (Out-Of-Memory Crash):** Khi người chơi nhận cuộc gọi đến, mở thông báo hoặc game tải thêm asset cảnh mới, hệ điều hành Android kích hoạt **Low Memory Killer (LMK)** hoặc iOS kích hoạt daemon **jetsam** để gửi tín hiệu `SIGKILL` tiêu diệt tiến trình game ngay lập tức mà không để lại bất kỳ dòng Exception nào trong log C#!

---

## 2. Cạm bẫy hủy hàng loạt: Naive Cleanup và CPU Spike

Khi nhận thức được nguy cơ của Pool Bloat, giải pháp phản xạ đầu tiên mà nhiều người thường nghĩ tới là: *“Khi hết combat, chỉ cần duyệt một vòng lặp và gọi Destroy() toàn bộ các object đang nhàn rỗi là xong”*.

```csharp
// CÁCH TIẾP CẬN BAN ĐẦU: TIỆN TAY NHƯNG GÂY ĐỨNG HÌNH
public class NaivePoolCleanupDemo : MonoBehaviour
{
    private readonly Queue<GameObject> _idlePool = new();

    public void OnWaveCompleted()
    {
        // BẪY HIỆU NĂNG: Hủy hàng trăm object cùng lúc trong 1 frame
        while (_idlePool.Count > 50)
        {
            var obj = _idlePool.Dequeue();
            Destroy(obj); // Kích hoạt dồn dập Native Deallocation
        }
    }
}
```

Cách làm này tạo ra một thảm họa hiệu năng khác: **CPU Lag Spike**.

Như đã phân tích ở các bài viết trước về chi phí engine, lệnh `Destroy()` trong Unity không chỉ đơn giản là gán biến về null. Nó kích hoạt một chuỗi dọn dẹp nặng nề ở tầng C++:

- Gỡ bỏ node khỏi cây Transform Hierarchy.
- Hủy đăng ký khỏi hệ thống PhysX Broadphase.
- Giải phóng các bộ đệm Native C++ liên quan.

Nếu thực hiện thao tác này đồng loạt cho 500 đến 800 đối tượng trong cùng một khung hình duy nhất, Main Thread của Unity sẽ bị đóng băng từ 100ms đến 250ms. Người chơi vừa kết thúc trận đánh căng thẳng thì game bị giật khựng, tạo cảm giác thiếu ổn định.

Để giải quyết triệt để cả hai bài toán (vừa không neo giữ RAM đỉnh, vừa không gây đứng hình), chúng ta cần một kiến trúc bể chứa có khả năng tự điều tiết dung lượng theo nhịp độ game.

---

## 3. Kiến trúc 4 Chiến Lược Kiểm Soát Bể Chứa Linh Hoạt

Dưới đây là sơ đồ tổng quan mô tả quy trình tiếp nhận đối tượng, áp đặt trần cứng, tái sử dụng và cơ chế thu hẹp tự động theo từng khung hình:

```mermaid
flowchart LR
    A["Yêu cầu lấy Object"] --> B{"Bể chứa còn trống?"}
    B -->|"Còn instance nhàn rỗi"| C["Lấy từ Queue & Reset"]
    B -->|"Hết & Vượt trần maxSize"| D["FIFO Steal: Bốc instance cũ nhất"]
    B -->|"Hết & Dưới trần"| E["Instantiate instance mới"]

    F["Trả Object về Pool"] --> G{"Idle >= maxSize?"}
    G -->|"Đạt trần"| H["Overflow Destroy ngay"]
    G -->|"Chưa đầy trần"| I["Enqueue vào hàng chờ"]

    I --> J["Hết combat & Idle > Base"]
    J --> K["Time-Sliced Auto-Trim: Hủy 1-2 obj/frame"]
```

Quy trình vận hành dựa trên 4 chiến lược kết hợp:

### Chiến lược 1: Thiết lập trần cứng (maxSize) và Chính sách xử lý tràn

Từ Unity 2021 trở lên, lớp `UnityEngine.Pool.ObjectPool<T>` đã tích hợp sẵn cơ chế kiểm soát dung lượng thông qua hai tham số: `defaultCapacity` (kích thước thường trực) và `maxSize` (ngưỡng trần tối đa).

Khi kho chứa nhàn rỗi đạt tới `maxSize`, chúng ta áp dụng 3 chính sách tùy theo tính chất đối tượng:

1. **Overflow Destroy (Hủy khi trả về):** Trong đợt bùng nổ, nếu nhu cầu vượt quá trần, hệ thống vẫn tạm thời sinh thêm instance để đảm bảo đầy đủ hiệu ứng hình ảnh. Nhưng khi các instance này hoàn thành nhiệm vụ và được gọi `Release()`, nếu hàng chờ nhàn rỗi đã chạm trần `maxSize`, Pool sẽ không lưu trữ thêm mà gọi thẳng delegate `actionOnDestroy` để hủy ngay lập tức.
2. **FIFO Stealing (Cướp quyền ưu tiên cho đối tượng trang trí):** Rất hiệu quả cho vết đạn trên tường (Bullet Decals), vết máu hay vỏ đạn rơi. Chúng ta cố định trần ở mức 50 instance. Khi viên đạn thứ 51 va chạm, thay vì sinh thêm một vết đạn mới làm phình bể chứa, hệ thống tự động bốc instance vết đạn cũ nhất đang hiển thị trên bản đồ để đưa tới vị trí va chạm mới. Bộ nhớ được giữ phẳng tuyệt đối ở đúng 50 instance mà mắt thường người chơi không thể nhận ra sự dịch chuyển.
3. **Spawn Dropping (Từ chối kích hoạt):** Với các đối tượng thứ yếu như khói bụi phụ hoặc số sát thương nhảy (Damage Numbers), khi số lượng đang hoạt động vượt ngưỡng an toàn, hệ thống chủ động bỏ qua yêu cầu spawn tiếp theo để bảo vệ nhịp khung hình.

### Chiến lược 2: Time-sliced Auto-Trimming (Thu hẹp thái mỏng theo thời gian)

Sau khi trận combat cao điểm kết thúc, số lượng object nhàn rỗi trong kho có thể đang ở mức cao (ví dụ 300 instance, trong khi nhu cầu bình thường chỉ cần 50 instance).

Hệ thống theo dõi thời gian nhàn rỗi. Nếu sau một khoảng thời gian chờ (cooldown, ví dụ 15 đến 20 giây) mà số lượng idle vẫn vượt quá `defaultCapacity`, một tiến trình thu hẹp sẽ được kích hoạt.

Thay vì gọi vòng lặp hủy hàng loạt, tiến trình này sử dụng Coroutine hoặc nhịp frame để **thái mỏng công việc**: mỗi khung hình chỉ tiêu hủy từ 1 đến 2 instance. Quá trình thu hẹp 250 instance dư thừa sẽ diễn ra êm ả trong khoảng 2 đến 4 giây. Dung lượng RAM Native được giải phóng dần dần mà nhịp render 60 FPS vẫn duy trì ổn định.

### Chiến lược 3: Phân tầng ưu tiên đối tượng (Priority Pooling)

Không nên áp dụng cùng một chính sách quản lý cho mọi đối tượng trong dự án:

- **Nhóm cốt lõi (Gameplay Critical):** Đạn của nhân vật chính, các loại quái vật chính. Nhóm này cần được nạp sẵn (Pre-warm) từ đầu màn chơi với số lượng vừa đủ và **không áp dụng cơ chế tự động tiêu hủy** để đảm bảo tốc độ phản hồi tức thì, không bị độ trễ nạp prefab giữa trận đánh.
- **Nhóm phụ trợ (Cosmetic & Audio):** Hiệu ứng tia lửa va chạm, khói bụi, vỏ đạn, âm thanh nổ và text hiển thị sát thương. Nhóm này chiếm số lượng áp đảo nhưng giá trị vòng đời ngắn. Bắt buộc siết trần `maxSize` chặt chẽ, áp dụng FIFO Stealing và ưu tiên dọn dẹp ngay khi combat hạ nhiệt.

### Chiến lược 4: Chốt chặn an toàn với Application.lowMemory

Hệ điều hành di động luôn gửi tín hiệu cảnh báo bộ nhớ trước khi thực sự tiêu diệt tiến trình. Trong Unity, chúng ta có thể đăng ký lắng nghe sự kiện `Application.lowMemory`.

Khi sự kiện này kích hoạt, đó là dấu hiệu RAM thiết bị đã chạm vạch báo động đỏ. Hệ thống Pool sẽ lập tức thực thi giao thức phòng vệ khẩn cấp:

- Xả sạch toàn bộ các đối tượng nhàn rỗi trong các bể chứa phụ trợ (VFX, SFX, Decals).
- Đưa các bể chứa về dung lượng sàn tối thiểu.
- Kích hoạt `Resources.UnloadUnusedAssets()` để dọn dẹp các asset C++ mồ côi không còn thành phần nào tham chiếu.

---

## 4. Hiện thực Code C# và Unit Test kiểm chứng

Để áp dụng các chiến lược trên vào dự án mà vẫn đảm bảo khả năng kiểm thử độc lập (Testable Architecture) không phụ thuộc chặt chẽ vào MonoBehaviour, chúng ta xây dựng lớp điều phối bể chứa `BoundedAutoTrimPool<T>`.

Giả sử trong một dự án Roguelike Swarm, chúng ta có hệ thống đạn và hiệu ứng vết đạn cần kiểm soát chặt chẽ dung lượng:

```csharp
using System;
using System.Collections.Generic;
using NUnit.Framework;

public interface IPoolItem
{
    bool IsActive { get; set; }
    void ResetState();
}

public class MockBullet : IPoolItem
{
    public int Id { get; }
    public bool IsActive { get; set; }
    public bool WasDestroyed { get; private set; }

    public MockBullet(int id)
    {
        Id = id;
        IsActive = false;
        WasDestroyed = false;
    }

    public void ResetState()
    {
        IsActive = true;
    }

    public void MarkDestroyed()
    {
        WasDestroyed = true;
    }
}

public class BoundedAutoTrimPool<T> where T : class, IPoolItem
{
    private readonly Func<T> _factory;
    private readonly Action<T> _destroyAction;
    private readonly int _defaultCapacity;
    private readonly int _maxSize;

    private readonly Queue<T> _idleQueue = new();
    private readonly List<T> _activeList = new();

    public int IdleCount => _idleQueue.Count;
    public int ActiveCount => _activeList.Count;
    public int TotalCount => IdleCount + ActiveCount;

    public BoundedAutoTrimPool(Func<T> factory, Action<T> destroyAction, int defaultCapacity, int maxSize)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _destroyAction = destroyAction ?? throw new ArgumentNullException(nameof(destroyAction));
        _defaultCapacity = defaultCapacity;
        _maxSize = maxSize;
    }

    public T Get()
    {
        T item;
        if (_idleQueue.Count > 0)
        {
            item = _idleQueue.Dequeue();
        }
        else
        {
            item = _factory();
        }

        item.ResetState();
        _activeList.Add(item);
        return item;
    }

    public T GetWithFifoSteal()
    {
        // Khi đã đạt trần maxSize và không còn object rảnh rỗi, cướp instance active cũ nhất
        if (_idleQueue.Count == 0 && TotalCount >= _maxSize && _activeList.Count > 0)
        {
            var oldest = _activeList[0];
            _activeList.RemoveAt(0);
            oldest.ResetState();
            _activeList.Add(oldest);
            return oldest;
        }

        return Get();
    }

    public void Release(T item)
    {
        if (item == null) return;

        _activeList.Remove(item);
        item.IsActive = false;

        // Nếu kho nhàn rỗi đã chạm trần maxSize, tiến hành Overflow Destroy ngay
        if (_idleQueue.Count >= _maxSize)
        {
            _destroyAction(item);
        }
        else
        {
            _idleQueue.Enqueue(item);
        }
    }

    public int TrimIdle(int countToTrim)
    {
        int trimmed = 0;
        while (_idleQueue.Count > _defaultCapacity && trimmed < countToTrim)
        {
            var item = _idleQueue.Dequeue();
            _destroyAction(item);
            trimmed++;
        }
        return trimmed;
    }

    public int FlushAllIdle()
    {
        int count = _idleQueue.Count;
        while (_idleQueue.Count > 0)
        {
            var item = _idleQueue.Dequeue();
            _destroyAction(item);
        }
        return count;
    }
}

[TestFixture]
public class BoundedPoolTests
{
    private int _idCounter;
    private readonly List<MockBullet> _destroyedBullets = new();

    private MockBullet CreateBullet() => new(++_idCounter);
    private void DestroyBullet(MockBullet b)
    {
        b.MarkDestroyed();
        _destroyedBullets.Add(b);
    }

    [SetUp]
    public void Setup()
    {
        _idCounter = 0;
        _destroyedBullets.Clear();
    }

    [Test]
    public void Pool_ExceedingMaxSize_TriggersOverflowDestroyOnRelease()
    {
        var pool = new BoundedAutoTrimPool<MockBullet>(CreateBullet, DestroyBullet, defaultCapacity: 2, maxSize: 3);

        var b1 = pool.Get();
        var b2 = pool.Get();
        var b3 = pool.Get();
        var b4 = pool.Get(); // Đợt burst sinh thêm viên thứ 4

        Assert.AreEqual(4, pool.ActiveCount);

        pool.Release(b1);
        pool.Release(b2);
        pool.Release(b3); // Kho nhàn rỗi đầy 3 slot

        Assert.AreEqual(3, pool.IdleCount);
        Assert.AreEqual(0, _destroyedBullets.Count);

        // Trả viên thứ 4 khi kho đã đầy -> Overflow Destroy được kích hoạt
        pool.Release(b4);

        Assert.AreEqual(3, pool.IdleCount);
        Assert.AreEqual(1, _destroyedBullets.Count);
        Assert.IsTrue(b4.WasDestroyed);
    }

    [Test]
    public void FifoSteal_ReusesOldestActiveBullet_WithoutGrowingBeyondMaxSize()
    {
        var pool = new BoundedAutoTrimPool<MockBullet>(CreateBullet, DestroyBullet, defaultCapacity: 1, maxSize: 3);

        var b1 = pool.GetWithFifoSteal();
        var b2 = pool.GetWithFifoSteal();
        var b3 = pool.GetWithFifoSteal();

        Assert.AreEqual(3, pool.TotalCount);
        Assert.AreEqual(1, b1.Id);

        // Bắn viên thứ 4: Pool đã chạm trần 3 -> Tự động tái sinh lại viên b1 (cũ nhất)
        var b4 = pool.GetWithFifoSteal();

        Assert.AreEqual(3, pool.TotalCount);
        Assert.AreEqual(b1.Id, b4.Id);
        Assert.AreEqual(0, _destroyedBullets.Count);
    }

    [Test]
    public void AutoTrim_SlicesDestruction_ReducesIdleCountToDefaultCapacity()
    {
        var pool = new BoundedAutoTrimPool<MockBullet>(CreateBullet, DestroyBullet, defaultCapacity: 2, maxSize: 10);

        var bullets = new List<MockBullet>();
        for (int i = 0; i < 6; i++) bullets.Add(pool.Get());
        foreach (var b in bullets) pool.Release(b);

        Assert.AreEqual(6, pool.IdleCount);

        // Khung hình 1: Hủy 2 viên
        int trimmed1 = pool.TrimIdle(countToTrim: 2);
        Assert.AreEqual(2, trimmed1);
        Assert.AreEqual(4, pool.IdleCount);

        // Khung hình 2: Hủy tiếp 2 viên -> Về đúng defaultCapacity (2)
        int trimmed2 = pool.TrimIdle(countToTrim: 2);
        Assert.AreEqual(2, trimmed2);
        Assert.AreEqual(2, pool.IdleCount);

        // Khung hình 3: Đã ở mức defaultCapacity, không tiêu hủy thêm
        int trimmed3 = pool.TrimIdle(countToTrim: 2);
        Assert.AreEqual(0, trimmed3);
        Assert.AreEqual(2, pool.IdleCount);
        Assert.AreEqual(4, _destroyedBullets.Count);
    }

    [Test]
    public void EmergencyLowMemory_FlushesAllIdleInstancesImmediately()
    {
        var pool = new BoundedAutoTrimPool<MockBullet>(CreateBullet, DestroyBullet, defaultCapacity: 5, maxSize: 10);

        var bullets = new List<MockBullet>();
        for (int i = 0; i < 5; i++) bullets.Add(pool.Get());
        foreach (var b in bullets) pool.Release(b);

        Assert.AreEqual(5, pool.IdleCount);

        // Tín hiệu Low Memory kích hoạt xả sạch các đối tượng nhàn rỗi
        int flushed = pool.FlushAllIdle();

        Assert.AreEqual(5, flushed);
        Assert.AreEqual(0, pool.IdleCount);
        Assert.AreEqual(5, _destroyedBullets.Count);
    }
}
```

---

## Bảng Phân Tích Đánh Đổi: So Sánh 4 Chiến Lược Quản Lý Bể Chứa

Không có một cấu hình duy nhất nào tối ưu cho mọi tình huống. Mỗi chiến lược đều mang lại lợi ích cụ thể kèm theo chi phí đánh đổi:

| Chiến lược | Ưu điểm kỹ thuật | Rủi ro và chi phí đánh đổi | Ngữ cảnh áp dụng thực tế |
| --- | --- | --- | --- |
| **Không giới hạn (Unbounded Pool)** | Tốc độ truy xuất nhanh nhất, không bao giờ tốn chi phí Destroy giữa trận | Neo giữ Peak Memory vĩnh viễn, dễ bị OS trảm tiến trình do tràn RAM | Game PC hoặc Console có dung lượng RAM dồi dào, phạm vi spawn vật thể hẹp |
| **Trần cứng & Overflow Destroy** | Giới hạn dung lượng RAM tối đa, ngăn chặn việc phình to không kiểm soát | Tốn thêm CPU Native Deallocation khi các instance vượt trần trả về | Đạn phụ trợ, quái vật thông thường trong các đợt bùng nổ ngắn |
| **FIFO Stealing (Cướp quyền)** | RAM giữ phẳng tuyệt đối, 0 GC Alloc, 0 chi phí Instantiate hay Destroy mới | Đối tượng cũ đang hiển thị bị biến mất đột ngột nếu trần đặt quá thấp | Vết đạn trên tường, vết chém kiếm, vỏ đạn rơi, hiệu ứng khói va chạm |
| **Time-sliced Auto-Trimming** | Giải phóng RAM Native sau cao điểm, loại bỏ hoàn toàn hiện tượng khựng khung hình | Cần thêm logic Coroutine hoặc Timer giám sát, code phức tạp hơn | Hệ thống bể chứa tổng cho game di động quy mô vừa và lớn |

---

## Đúc kết thực tế

Trong phát triển game thương mại, Object Pool là một công cụ mạnh mẽ nhưng không phải là một chiếc hộp ma thuật có thể chứa đựng vô hạn mọi thứ.

1. **Hiểu rõ tảng băng Native:** Bộ nhớ của GameObject nằm chủ yếu ở Transform Hierarchy, Render Buffer và PhysX. Giữ hàng nghìn đối tượng nhàn rỗi đồng nghĩa với việc lãng phí bộ nhớ Native thực tế.
2. **Luôn đặt trần `maxSize`:** Không bao giờ để một bể chứa tự do mở rộng mà không có giới hạn trên nền tảng di động.
3. **Thái mỏng thay vì dồn toa:** Thao tác dọn dẹp bộ nhớ cần được chia nhỏ qua từng khung hình để bảo vệ nhịp độ render 60 FPS ổn định.
4. **Tự vệ trước OS:** Đăng ký `Application.lowMemory` như một phao cứu sinh để chủ động hạ tải trước khi hệ điều hành buộc phải can thiệp.
