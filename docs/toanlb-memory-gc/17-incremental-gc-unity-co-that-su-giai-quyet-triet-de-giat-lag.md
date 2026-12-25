---
title: "Incremental GC trong Unity: Liệu có thực sự giải quyết triệt để giật lag?"
url: https://toanlb.dev/posts/incremental-gc-unity-co-that-su-giai-quyet-triet-de-giat-lag/
date: 2026-10-29
reading_time: "~16 phút đọc"
tags: [memory-garbage-collection]
---

# Incremental GC trong Unity: Liệu có thực sự giải quyết triệt để giật lag?

> Nguồn: https://toanlb.dev/posts/incremental-gc-unity-co-that-su-giai-quyet-triet-de-giat-lag/  
> Ngày đăng: 29 Oct, 2026 • ~16 phút đọc

Khi Unity chính thức kích hoạt Incremental Garbage Collection mặc định trong các phiên bản Unity 2021 LTS và Unity 6, không ít anh em lập trình viên thở phào nhẹ nhõm. Cảm giác chung lúc bấy giờ là kỷ nguyên của những cú giật hình (stutter/hitch) kéo dài 50ms đến 100ms do Garbage Collector đã hoàn toàn khép lại.

Nhiều đội ngũ bắt đầu nới lỏng kỷ luật tối ưu bộ nhớ: thoải mái `new` object trong vòng lặp game, vô tư nối chuỗi hiển thị chỉ số, lạm dụng LINQ và closure trong các hàm xử lý va chạm. Suy nghĩ phổ biến là: nếu Unity đã chia nhỏ thời gian quét rác thành từng lát cắt chỉ 2 đến 3 mili-giây mỗi frame, thì làm sao game có thể giật lag được nữa?

Thế nhưng, thực tế trong môi trường production lại dội một gáo nước lạnh. Khi đưa dự án vào giai đoạn thử nghiệm tải nặng, chẳng hạn một màn chơi Roguelike Swarm với hàng ngàn quái vật cùng lao vào giao tranh, chỉ cần người chơi kích hoạt một kỹ năng diện rộng dọn sạch màn hình, toàn bộ game lập tức khựng lại một nhịp thấy rõ. Bật Unity Profiler lên kiểm tra, chúng ta vẫn thấy một cột đỏ mang tên `GarbageCollector.CollectIncremental` hoặc `GC.Collect` vọt lên tới 60ms, xé toạc frame budget 16.6ms của mục tiêu 60 FPS.

Tại sao một tính năng được thiết kế để triệt tiêu Stop-the-World lại vẫn gây sụt giảm khung hình đột ngột? Dưới nắp ca-pô, Incremental GC hoạt động ra sao và đâu mới là giải pháp căn cơ cho bài toán hiệu năng?

---

## Bản chất bên dưới: Boehm GC và cơ chế Time Slicing

Để hiểu vì sao giật lag vẫn tiếp diễn, chúng ta cần phân tích nền tảng của bộ thu gom rác mà Unity đang sử dụng: **Boehm-Demers-Weiser Garbage Collector ([Boehm GC](https://toanlb.dev/posts/tai-sao-gc-da-thu-gom-nhung-ram-khong-giam-heap-fragmentation/))**.

```mermaid
flowchart LR
    subgraph STW["Stop-the-World GC (Truyền thống)"]
        direction TB
        A1["Heap chạm ngưỡng"] -->|"Freeze toàn bộ Main Thread"| A2["Mark toàn bộ cây Root"]
        A2 -->|"Sweep dọn sạch rác"| A3["Spike khựng 50ms - 100ms"]
    end

    subgraph IGC["Incremental GC (Unity Hiện tại)"]
        direction TB
        B1["Pha Mark chia nhỏ 3ms"] -->|"Alloc vừa phải"| B2["Làm mịn qua nhiều frame"]
        B1 -->|"Alloc dồn dập vượt ngưỡng"| B3["Cưỡng bức Full STW Spike"]
    end

    subgraph ZERO["Giải Pháp Gốc Rễ (Zero-Alloc)"]
        direction TB
        C1["Reusable Buffers"] -->|"Tránh cấp phát Heap"| C2["GC Alloc = 0 bytes"]
        C2 -->|"Không kích hoạt GC"| C3["Duy trì 60 FPS ổn định"]
    end

    STW -.->|"Tiến hóa lên"| IGC
    IGC -.->|"Khắc phục triệt để bởi"| ZERO
```

Khác với Garbage Collector có phân thế hệ và tự dồn mảnh (Generational & Compacting) của .NET CLR hiện đại trên máy tính, Boehm GC trong Unity là một bộ thu gom rác **không phân thế hệ (non-generational)** và **không dồn mảnh bộ nhớ (non-compacting)**.

Trong cơ chế Stop-the-World truyền thống, quy trình thu gom rác vận hành qua hai giai đoạn riêng biệt:

1. **Giai đoạn Mark (Đánh dấu):** Main Thread bị đóng băng hoàn toàn. GC bắt đầu duyệt từ các GC Root (biến static, con trỏ trên thread stack, handle native) để truy vết mọi đối tượng còn đang sống trên Managed Heap.
2. **Giai đoạn Sweep (Quét dọn):** GC duyệt qua các khối nhớ trên Heap, gom những vùng nhớ không được đánh dấu vào danh sách ô trống (Free List) để tái cấp phát trong tương lai.

Điểm nghẽn lớn nhất của cách làm truyền thống nằm ở giai đoạn Mark: nếu Managed Heap chứa hàng triệu đối tượng, thời gian duyệt cây tham chiếu sẽ kéo dài hàng chục mili-giây, khiến toàn bộ logic game và render phải đứng chờ.

### Incremental GC thực sự làm được gì?

Incremental GC trong Unity can thiệp trực tiếp vào giai đoạn **Mark**. Thay vì duyệt toàn bộ cây tham chiếu trong một lần dừng dài, Unity chia nhỏ công việc này thành nhiều phần nhỏ (Time Slices).

Mỗi frame, sau khi hoàn thành cập nhật logic và render, Unity dành ra một khoảng thời gian nhàn rỗi ở cuối frame (thường cấu hình qua API `GarbageCollector.incrementalTimeSliceNanoseconds`, mặc định là 3.000.000 nanogiây tương đương 3ms) để GC tiến hành đánh dấu một phần các đối tượng. Khi hết thời gian ngân sách 3ms, GC tạm dừng, trả lại quyền điều khiển cho engine chuẩn bị frame tiếp theo. Khi pha Mark hoàn tất sau nhiều frame liên tiếp, pha Sweep mới được thực thi. Nếu game bật VSync (`QualitySettings.vSyncCount > 0`) hoặc khóa FPS (`Application.targetFrameRate`), runtime còn có thể linh hoạt tận dụng phần thời gian nhàn rỗi (idle frametime) còn lại trước nhịp render tiếp theo để dọn rác.

Về mặt lý thuyết, việc chia nhỏ công việc giúp phân tán chi phí thu gom rác đều đặn qua các frame, loại bỏ đỉnh nhọn (spike) 50ms thành các đoạn gánh tải 2ms đến 3ms nhẹ nhàng.

---

## 4 Lý do khiến Incremental GC không thể dập tắt giật lag

Nếu Incremental GC đã chia nhỏ thời gian quét, vậy tại sao game thực tế vẫn bị khựng hình? Dưới đây là 4 nguyên nhân kỹ thuật mà mọi Unity developer cần nắm rõ.

### 1. Tốc độ cấp phát vượt quá tốc độ dọn rác: Cưỡng bức Stop-the-World

Đây là nguyên nhân phổ biến nhất khiến các dự án bị crash hoặc rớt frame hàng loạt.

Giả sử ngân sách thời gian của Incremental GC là 3ms mỗi frame. Trong 3ms đó, GC chỉ có thể quét và giải phóng một lượng bộ nhớ hữu hạn. Nếu trong lúc đó, gameplay loop của chúng ta liên tục sinh rác với tốc độ 200 KB đến 500 KB mỗi frame vì liên tục spawn quái, tạo delegate hay gọi hàm trả về mảng mới, lượng rác sinh ra sẽ nhanh hơn rất nhiều so với tốc độ đánh dấu của GC.

Khi một hàm cần cấp phát một vùng nhớ mà dung lượng còn trống trong Free List của Managed Heap không thể đáp ứng, runtime **không thể hoãn việc cấp phát sang frame tiếp theo**. Để tránh việc chương trình bị ném ngoại lệ hết bộ nhớ (`OutOfMemoryException`), engine bắt buộc phải kích hoạt một chu kỳ thu gom toàn diện đồng bộ (**Forced Synchronous Stop-the-World Collection**) ngay tại thời điểm đó.

Toàn bộ công đoạn chia nhỏ lát cắt thời gian lập tức bị vô hiệu hóa. Main Thread dừng lại đột ngột để dọn sạch toàn bộ Heap, tạo ra cú lag khung hình đúng lúc người chơi đang thực hiện pha hành động cao trào.

### 2. Chi phí ẩn của Write Barrier

Để pha Mark có thể chạy ngắt quãng qua nhiều frame trong khi code C# của game vẫn đang biến đổi dữ liệu, runtime phải giải quyết một bài toán hóc búa: Điều gì xảy ra nếu một đối tượng đã được GC quét xong (đánh dấu màu đen) lại được code game gán thêm tham chiếu tới một đối tượng mới tạo chưa được quét (màu trắng)?

Nếu không có cơ chế giám sát, GC sẽ tưởng đối tượng mới tạo là rác và thu hồi nhầm, dẫn tới hỏng vùng nhớ (Memory Corruption).

Để ngăn chặn điều này, Incremental GC bắt buộc phải bật tính năng **Write Barrier**. Mỗi khi code C# thực hiện một thao tác ghi hoặc thay đổi con trỏ tham chiếu (`objectA.field = objectB`), một đoạn mã nhỏ do compiler/runtime sinh ra sẽ nhảy vào can thiệp để đánh dấu lại trạng thái của object vào bảng theo dõi.

Hậu quả là:

- Mọi thao tác ghi tham chiếu reference type trong toàn bộ source code đều phải cõng thêm một khoản chi phí CPU nhỏ.
- Tổng thời gian CPU mà thiết bị tiêu tốn cho quá trình quản lý bộ nhớ qua 1.000 frame có Incremental GC thực chất **cao hơn** so với Stop-the-World truyền thống. Nó chỉ đổi một đỉnh nhọn lớn lấy một mức tải nền cao hơn và dàn trải hơn.

### 3. Phân mảnh bộ nhớ (Heap Fragmentation)

Boehm GC không di chuyển đối tượng để dồn các ô nhớ trống lại gần nhau (Non-compacting).

Khi chúng ta liên tục cấp phát rồi giải phóng các đối tượng có kích thước lớn nhỏ khác nhau, Managed Heap sẽ thủng lỗ chỗ như một miếng pho mát Thụy Sĩ. Hãy tưởng tượng tổng dung lượng trống trên Heap còn tới 10 MB, nhưng lại bị xé vụn thành 10.000 lỗ trống nhỏ, mỗi lỗ chỉ rộng 1 KB nằm rải rác.

Khi game cần tạo một mảng bộ đệm âm thanh hoặc danh sách dữ liệu liên tục có kích thước 64 KB, GC rà soát toàn bộ Free List và nhận thấy **không có một ô trống liên tục nào đủ lớn** để chứa 64 KB đó.

Lúc này, Unity không còn lựa chọn nào khác ngoài việc gọi API hệ điều hành để xin cấp thêm một khối bộ nhớ ảo mới mở rộng Heap. Quá trình xin cấp phát bộ nhớ từ OS trên các thiết bị di động (Android/iOS) là một thao tác hệ thống rất chậm, thường gây ra một cú đơ khung hình rõ rệt. Quan trọng hơn, vùng nhớ Managed Heap một khi đã phình to từ OS sẽ gần như không bao giờ được trả lại cho hệ thống, làm tăng nguy cơ bị hệ điều hành tiêu diệt tiến trình (Out of Memory Kill).

### 4. Giai đoạn Sweep và dọn dẹp Native Shell

Mặc dù Incremental GC chia nhỏ giai đoạn Mark, nhưng giai đoạn Sweep và các công việc liên quan tới việc giải phóng các đối tượng `UnityEngine.Object` (vốn có một vỏ Managed Shell bọc lấy con trỏ Native C++) vẫn tiêu tốn chu kỳ xử lý đáng kể trên Main Thread. Khi một lượng lớn đối tượng đồng thời bị phá hủy, chi phí dọn dẹp các handle native vẫn có thể tạo ra những cú sụt FPS ngoài mong muốn.

---

## Giải pháp thực tế: Thiết kế Zero-Alloc trong vòng lặp game

Như vậy, Incremental GC chỉ đóng vai trò là một “liều thuốc giảm đau” giúp làm mịn các đợt dọn dẹp định kỳ vừa phải, chứ hoàn toàn không phải là “phương thuốc chữa lành” cho thói quen xả rác bộ nhớ.

Phương pháp triệt để duy nhất để loại bỏ giật lag trên mobile là kiểm soát **GC Alloc = 0 bytes** bên trong mọi vòng lặp cập nhật thường xuyên (`Update`, [`FixedUpdate`](https://toanlb.dev/posts/tai-sao-khong-xu-ly-toan-bo-logic-trong-fixedupdate/), `LateUpdate`, hoặc các listener nhận tín hiệu liên tục).

Để minh họa, chúng ta hãy xét một bài toán điển hình trong game Roguelike Swarm: Hệ thống quét và gây sát thương diện rộng cho các thực thể xung quanh nhân vật chính giữa một bầy 1.000 quái vật.

### Cách tiếp cận ban đầu: Tiện tay cấp phát gây quá tải cho GC

Trong giai đoạn làm prototype, nhiều anh em thường viết code theo thói quen tiện lợi: dùng LINQ để lọc mục tiêu, tạo danh sách mới mỗi lần kích hoạt, và bắn event kèm một instance class chứa thông tin sát thương:

```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Class dữ liệu sát thương gây cấp phát Heap mỗi lần tạo mới
public class DamageHitPayload
{
    public int TargetId { get; set; }
    public int DamageAmount { get; set; }

    public DamageHitPayload(int targetId, int damageAmount)
    {
        TargetId = targetId;
        DamageAmount = damageAmount;
    }
}

public class LegacyAreaDamageSystem : MonoBehaviour
{
    public event Action<DamageHitPayload> OnTargetDamaged;

    public void ProcessAreaDamage(float radius, List<int> allEnemyIds, Func<int, float> getDistanceFunc)
    {
        // LINQ Where và OrderBy tạo ra các delegate closure và object liệt kê trên Heap
        var targetsInRange = allEnemyIds
            .Where(id => getDistanceFunc(id) <= radius)
            .OrderBy(id => getDistanceFunc(id))
            .ToList(); // Cấp phát một List hoàn toàn mới

        foreach (var id in targetsInRange)
        {
            // Mỗi mục tiêu trúng đòn đều cấp phát một object payload mới
            var payload = new DamageHitPayload(id, 50);
            OnTargetDamaged?.Invoke(payload);
        }
    }
}
```

Nếu mỗi giây có 10 vụ nổ diện rộng, mỗi vụ nổ quét trúng 50 quái vật, đoạn code trên sẽ xả ra hàng ngàn đối tượng `DamageHitPayload`, hàng chục `List<int>`, cùng vô số delegate closure. Lượng rác này tích lũy lên tới hàng trăm kilobyte mỗi giây. Khi đó, ngân sách 3ms của Incremental GC bị bẻ gãy, và game sẽ hứng chịu cú giật lag Stop-the-World cưỡng bức ngay khi quái nổ tung.

### Giải pháp tối ưu: Bộ xử lý sát thương không cấp phát bộ nhớ

Để triệt tiêu hoàn toàn rác thải bộ nhớ, chúng ta chuyển đổi toàn bộ luồng xử lý sang mô hình [Zero-Allocation](https://toanlb.dev/posts/theo-duoi-zero-allocation-unity-kim-chi-nam-hay-chiec-bay/):

- Thay thế class dữ liệu bằng một `readonly struct` truyền theo dạng tham trị hoặc tham chiếu (`in`).
- Sử dụng bộ đệm tái sử dụng (Reusable Buffer) thay vì tạo danh sách mới.
- Thiết kế một class C# thuần độc lập đặt tên là `SpatialDamageProcessor` để phụ trách toàn bộ thuật toán lọc và tính toán sát thương mà không chạm vào Managed Heap.

Dưới đây là phần triển khai chi tiết:

```csharp
using System;

// 1. Dùng readonly struct thay cho class để nằm hoàn toàn trên Stack hoặc inline trong mảng
public readonly struct TargetHitResult : IEquatable<TargetHitResult>
{
    public readonly int TargetId;
    public readonly int DamageAmount;

    public TargetHitResult(int targetId, int damageAmount)
    {
        TargetId = targetId;
        DamageAmount = damageAmount;
    }

    public bool Equals(TargetHitResult other)
    {
        return TargetId == other.TargetId && DamageAmount == other.DamageAmount;
    }

    public override bool Equals(object obj)
    {
        return obj is TargetHitResult other && Equals(other);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(TargetId, DamageAmount);
    }
}

// 2. Class C# thuần do mình tự thiết kế để xử lý sát thương diện rộng không gây GC Alloc
public sealed class SpatialDamageProcessor
{
    private readonly TargetHitResult[] _resultBuffer;
    private readonly int _maxCapacity;
    private int _currentHitCount;

    public int MaxCapacity => _maxCapacity;
    public int CurrentHitCount => _currentHitCount;

    public SpatialDamageProcessor(int maxCapacity = 256)
    {
        _maxCapacity = maxCapacity > 0 ? maxCapacity : 256;
        _resultBuffer = new TargetHitResult[_maxCapacity];
        _currentHitCount = 0;
    }

    /// <summary>
    /// Thu thập các mục tiêu trong tầm quét và ghi trực tiếp vào buffer nội bộ tái sử dụng.
    /// Trả về số lượng phần tử thực tế được ghi nhận mà không cấp phát bất kỳ byte rác nào.
    /// </summary>
    public int EvaluateHits(int[] candidateIds, float[] candidateDistances, float radius, int baseDamage)
    {
        if (candidateIds == null || candidateDistances == null)
        {
            _currentHitCount = 0;
            return 0;
        }

        int totalCandidates = Math.Min(candidateIds.Length, candidateDistances.Length);
        int hitCount = 0;

        for (int i = 0; i < totalCandidates; i++)
        {
            if (candidateDistances[i] <= radius)
            {
                if (hitCount < _maxCapacity)
                {
                    _resultBuffer[hitCount] = new TargetHitResult(candidateIds[i], baseDamage);
                    hitCount++;
                }
                else
                {
                    // Đã chạm giới hạn buffer, dừng quét an toàn để tránh tràn mảng
                    break;
                }
            }
        }

        _currentHitCount = hitCount;
        return hitCount;
    }

    /// <summary>
    /// Đọc kết quả từ buffer đã được đánh giá thông qua chỉ số.
    /// Chặn biên nghiêm ngặt theo số mục tiêu hợp lệ thực tế (_currentHitCount).
    /// </summary>
    public TargetHitResult GetHit(int index)
    {
        if (index < 0 || index >= _currentHitCount)
        {
            throw new ArgumentOutOfRangeException(nameof(index), "Chỉ số vượt quá số lượng mục tiêu hợp lệ.");
        }

        return _resultBuffer[index];
    }

    /// <summary>
    /// Đưa các ô trong buffer về trạng thái mặc định mà không giải phóng mảng.
    /// Dùng Array.Clear chuẩn runtime để reset trạng thái sạch sẽ.
    /// </summary>
    public void ClearBuffer(int countToClear)
    {
        int limit = Math.Min(countToClear, _maxCapacity);
        if (limit > 0)
        {
            Array.Clear(_resultBuffer, 0, limit);
        }
        _currentHitCount = 0;
    }
}
```

Trong kiến trúc này, toàn bộ mảng `_resultBuffer` được cấp phát đúng một lần duy nhất lúc khởi tạo game. Ở mỗi frame diễn ra combat:

1. Mảng dữ liệu khoảng cách được truyền vào trực tiếp.
2. Hàm `EvaluateHits` duyệt mảng bằng vòng lặp `for` truyền thống, ghi kết quả vào buffer tĩnh và trả về số nguyên `hitCount`.
3. Số lượng GC Alloc sinh ra trong suốt quá trình xử lý là **chính xác 0 bytes**.

---

### Kiểm chứng chất lượng với Unit Test NUnit

Để chứng minh kiến trúc xử lý sát thương diện rộng bằng buffer tái sử dụng hoạt động chuẩn xác 100%, bảo toàn dữ liệu và xử lý mượt mà các điều kiện biên trong môi trường production, chúng ta thiết lập bộ kiểm thử tự động với NUnit:

```csharp
using System;
using NUnit.Framework;

[TestFixture]
public class SpatialDamageProcessorTests
{
    [Test]
    public void EvaluateHits_NormalRange_PopulatesBufferCorrectly()
    {
        var processor = new SpatialDamageProcessor(maxCapacity: 10);
        int[] enemyIds = new int[] { 101, 102, 103, 104 };
        float[] distances = new float[] { 2.5f, 6.0f, 1.2f, 4.8f };
        float scanRadius = 3.0f;
        int baseDamage = 75;

        // Hành động: Quét với bán kính 3.0m, chỉ ID 101 (2.5m) và ID 103 (1.2m) thỏa mãn
        int hits = processor.EvaluateHits(enemyIds, distances, scanRadius, baseDamage);

        Assert.AreEqual(2, hits);
        Assert.AreEqual(101, processor.GetHit(0).TargetId);
        Assert.AreEqual(75, processor.GetHit(0).DamageAmount);
        Assert.AreEqual(103, processor.GetHit(1).TargetId);
        Assert.AreEqual(75, processor.GetHit(1).DamageAmount);
    }

    [Test]
    public void EvaluateHits_ExceedingCapacity_ClampsSafelyWithoutOverflow()
    {
        // Khởi tạo processor với dung lượng tối đa chỉ 2 phần tử
        var processor = new SpatialDamageProcessor(maxCapacity: 2);
        int[] enemyIds = new int[] { 1, 2, 3, 4, 5 };
        float[] distances = new float[] { 1.0f, 1.0f, 1.0f, 1.0f, 1.0f };

        int hits = processor.EvaluateHits(enemyIds, distances, radius: 5.0f, baseDamage: 100);

        // Đảm bảo số lượng hit được giới hạn an toàn ở mức 2, không gây ném ngoại lệ IndexOutOfRangeException
        Assert.AreEqual(2, hits);
        Assert.AreEqual(1, processor.GetHit(0).TargetId);
        Assert.AreEqual(2, processor.GetHit(1).TargetId);
    }

    [Test]
    public void EvaluateHits_NullOrEmptyInputs_ReturnsZeroHits()
    {
        var processor = new SpatialDamageProcessor(maxCapacity: 16);

        int nullHits = processor.EvaluateHits(null, null, 10.0f, 50);
        int emptyHits = processor.EvaluateHits(new int[0], new float[0], 10.0f, 50);

        Assert.AreEqual(0, nullHits);
        Assert.AreEqual(0, emptyHits);
    }

    [Test]
    public void ClearBuffer_ReusedAcrossFrames_ResetsBufferStateCleanly()
    {
        var processor = new SpatialDamageProcessor(maxCapacity: 4);
        int[] frame1Ids = new int[] { 201, 202 };
        float[] frame1Distances = new float[] { 1.0f, 2.0f };

        int hits1 = processor.EvaluateHits(frame1Ids, frame1Distances, 5.0f, 30);
        Assert.AreEqual(2, hits1);
        Assert.AreEqual(2, processor.CurrentHitCount);

        // Reset buffer cho frame tiếp theo: CurrentHitCount về 0 và chặn đọc dữ liệu cũ
        processor.ClearBuffer(hits1);
        Assert.AreEqual(0, processor.CurrentHitCount);
        Assert.Throws<ArgumentOutOfRangeException>(() => processor.GetHit(0));

        // Frame 2 tái sử dụng hoàn toàn bộ nhớ buffer
        int[] frame2Ids = new int[] { 301 };
        float[] frame2Distances = new float[] { 0.5f };
        int hits2 = processor.EvaluateHits(frame2Ids, frame2Distances, 5.0f, 90);

        Assert.AreEqual(1, hits2);
        Assert.AreEqual(1, processor.CurrentHitCount);
        Assert.AreEqual(301, processor.GetHit(0).TargetId);
        Assert.AreEqual(90, processor.GetHit(0).DamageAmount);
    }
}
```

---

## Bảng so sánh đánh đổi: Dựa dẫm Incremental GC vs Tự chủ Zero-Alloc

Không có giải pháp kỹ thuật nào là miễn phí. Dưới đây là bảng tổng hợp các yếu tố đánh đổi giữa việc phó mặc cho Incremental GC và việc chủ động đầu tư vào kiến trúc Zero-Allocation:

| Tiêu chí kỹ thuật | Dựa dẫm hoàn toàn vào Incremental GC | Chủ động thiết kế Zero-Allocation |
| --- | --- | --- |
| **Tốc độ viết code ban đầu** | Nhanh, thoải mái dùng LINQ, string format và `new` object | Tốn thời gian thiết kế cấu trúc dữ liệu và quản lý buffer |
| **Độ mượt khung hình (Frametime)** | Xuất hiện micro-stutter hoặc lag lớn khi allocation tăng vọt | Khung hình cực kỳ ổn định, triệt tiêu 100% GC pause spike |
| **Tiêu thụ CPU tổng thể** | Tốn thêm CPU cho Write Barrier và quản lý trạng thái ngắt | CPU chỉ tập trung xử lý game logic thuần túy |
| **Áp lực bộ nhớ RAM** | Managed Heap liên tục phình to do phân mảnh bộ nhớ (Fragmentation) | Managed Heap duy trì kích thước cố định, giảm thiểu nguy cơ OOM Crash |
| **Độ phức tạp mã nguồn** | Code ngắn gọn, dễ đọc với người mới | Đòi hỏi team nắm vững struct, memory lifecycle và NonAlloc API |
| **Khả năng viết Unit Test tự động** | Thường gắn chặt logic với MonoBehaviour và Scene | Dễ dàng bóc tách thành Pure C# Service để test tự động |

---

## Đúc kết thực tế

Incremental GC là một bước tiến vượt bậc của Unity trong việc cải thiện trải nghiệm chơi game, nhưng bản chất của nó là **một tấm lưới bảo hiểm giảm sốc**, chứ không phải là giấy phép để chúng ta xả rác tùy tiện trong code.

Để đưa một dự án game vận hành mượt mà ở mốc 60 FPS ổn định trên các dòng thiết bị di động tầm trung, anh em có thể ghi nhớ những nguyên tắc cốt lõi sau:

- **Hiểu đúng bản chất:** Incremental GC chỉ chia nhỏ pha Mark. Khi tốc độ cấp phát vượt quá khả năng xử lý của lát cắt 3ms, engine vẫn sẽ cưỡng bức chạy Stop-the-World toàn diện.
- **Tránh bẫy phân mảnh:** Boehm GC không dồn mảnh bộ nhớ. Việc liên tục tạo và hủy các mảng tạm thời sẽ làm vỡ vụn Heap và ép hệ điều hành cấp thêm RAM, gây tụt khung hình kéo dài.
- **Tập trung vào vòng lặp chính:** Hãy giữ cho hàm `Update`, `FixedUpdate` và các Coroutine chạy định kỳ đạt mức `GC Alloc = 0 bytes`. Dùng Reusable Buffers, NonAlloc APIs (`Physics.OverlapSphereNonAlloc`, `RaycastNonAlloc`), và thay thế class bằng struct khi truyền tải dữ liệu tạm thời.
- **Để Incremental GC làm đúng vai trò của nó:** Hãy để tính năng này dọn dẹp những khoản rác không thể tránh khỏi ở các tác vụ ngoại vi (như chuyển Scene, nạp UI tĩnh, hoặc tương tác menu), thay vì bắt nó phải dọn rác do vòng lặp gameplay chính tạo ra từng khung hình.
