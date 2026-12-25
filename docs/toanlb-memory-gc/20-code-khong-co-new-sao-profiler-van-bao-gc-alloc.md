---
title: "Code không có từ khóa 'new', sao Profiler vẫn báo GC Alloc? Mổ xẻ 4 thủ phạm sinh rác ngầm trong Unity"
url: https://toanlb.dev/posts/code-khong-co-new-sao-profiler-van-bao-gc-alloc/
date: 2026-10-24
reading_time: "~16 phút đọc"
tags: [memory-garbage-collection]
---

# Code không có từ khóa 'new', sao Profiler vẫn báo GC Alloc? Mổ xẻ 4 thủ phạm sinh rác ngầm trong Unity

> Nguồn: https://toanlb.dev/posts/code-khong-co-new-sao-profiler-van-bao-gc-alloc/  
> Ngày đăng: 24 Oct, 2026 • ~16 phút đọc

Khi phát triển các dự án game Unity đòi hỏi tần số khung hình cao và ổn định ở mức 60 FPS, nhiều lập trình viên thường có một trực giác quen thuộc: *“Chỉ khi nào gõ từ khóa `new` thì mã nguồn mới cấp phát đối tượng trên [Managed Heap](https://toanlb.dev/posts/tai-sao-gc-da-thu-gom-nhung-ram-khong-giam-heap-fragmentation/)”*.

Thế nhưng trong các đợt kiểm thử hiệu năng thực tế trên thiết bị di động, khi bật Unity Profiler lên quan sát phân đoạn chiến đấu hoặc di chuyển bản đồ lớn, cột `GC Alloc` trong `Update.ScriptRunBehaviourUpdate` vẫn nhảy đều đặn từ 20 KB đến 40 KB mỗi frame. Mở toàn bộ các class phụ trách combat và AI lên tìm kiếm từ khóa `new`, kết quả trả về là 0!

Hiện tượng này bắt nguồn từ việc trình biên dịch C# (Roslyn) và môi trường thực thi CLR ngầm chèn mã cấp phát bộ nhớ lên Heap mà không cần lập trình viên phải tường minh gõ lệnh `new`. Bốn thủ phạm kinh điển đứng sau 90% các đợt GC Spike này bao gồm: **Boxing, Closure, LINQ và String**.

---

## 1. Sơ đồ phân loại 4 nguồn rác ngầm trong Game Loop

Hiểu rõ cơ chế phát sinh rác của từng thành phần giúp chúng ta khoanh vùng và tối ưu hóa chính xác:

```mermaid
flowchart LR
    B1["<b>1. Boxing Allocation</b><br/>• Value type ép về object/interface<br/>• Cấp phát heap bọc giá trị<br/>• Khắc phục: Generic constraint"]
    B2["<b>2. Lambda Closure</b><br/>• Capture biến scope ngoài hoặc this<br/>• Sinh DisplayClass trên Heap<br/>• Khắc phục: Duyệt index/Static"]
    B3["<b>3. LINQ trong Loop</b><br/>• Iterator state machines<br/>• Boxing Struct Enumerator<br/>• Khắc phục: For loop & Buffer"]
    B4["<b>4. String Immutability</b><br/>• Toán tử + gọi string.Concat<br/>• getter .tag copy native string<br/>• Khắc phục: SetText & CompareTag"]

    B1 --> B2 --> B3 --> B4
```

---

## 2. Mổ xẻ 4 thủ phạm dưới góc nhìn Engine và CLR

### 2.1. Boxing: Khi Value Type bị bọc vào Reference Type

Trong kiến trúc .NET runtime, Value Type (các kiểu nguyên thủy như `int`, `float`, `bool` và `struct`) được cấp phát trực tiếp trên Stack của CPU hoặc nằm liên tục bên trong vùng nhớ của đối tượng chứa nó.

Tuy nhiên, khi một Value Type được gán vào một biến kiểu `object`, `System.ValueType`, hoặc truyền vào một tham số kiểu `interface`, CLR buộc phải thực hiện thao tác **Boxing**:

1. Cấp phát một ô nhớ mới trên Managed Heap có kích thước bằng kích thước dữ liệu của struct cộng thêm chi phí quản lý (Method Table Pointer và Sync Block Index, thường tốn 16 bytes trên nền tảng 64-bit).
2. Sao chép toàn bộ các byte dữ liệu từ Stack lên vùng nhớ Heap vừa cấp phát.
3. Trả về một con trỏ tham chiếu trỏ tới đối tượng trên Heap.

#### Những cạm bẫy Boxing thường gặp nhất:

- **`string.Format` và `Debug.Log($"HP: {hp}")`:** Phương thức `string.Format` nhận tham số `params object[]`. Việc truyền các số nguyên hay float vào đây sẽ kích hoạt boxing cho từng tham số, đồng thời cấp phát mảng `object[]` chứa chúng.
- **Struct implement Interface:** Lập trình viên định nghĩa struct để tối ưu bộ nhớ (ví dụ `struct CombatTargetData : IDamageable`). Nhưng khi truyền struct này vào một phương thức nhận interface dạng `void TakeDamage(IDamageable target) => target.ApplyDamage(10);`, runtime sẽ lập tức box struct `target` lên Managed Heap!
- **Giải pháp triệt tiêu:** Sử dụng Generics kèm ràng buộc Type Constraint `void TakeDamage<T>(ref T target) where T : struct, IDamageable`. Khi biên dịch, trình biên dịch C# phát ra chỉ thị IL `constrained. callvirt`. Trên cả Mono JIT lẫn IL2CPP AOT, engine sẽ gọi trực tiếp phương thức mà không thực hiện thao tác boxing struct lên Heap.

 Important

**Cạm bẫy logic âm thầm: Đột biến giá trị trên Boxed Struct (Mutation Bug):** Boxing một struct không chỉ xả rác bộ nhớ mà còn gây ra lỗi logic cực kỳ nguy hiểm. Khi ép kiểu struct sang interface, CLR tạo ra một bản sao (clone) độc lập hoàn toàn trên Heap. Lệnh `damageable.ApplyDamage(payload.Amount)` thực chất đang trừ máu trên bản copy tạm thời đó. Struct gốc trong mảng hoặc danh sách vẫn giữ nguyên lượng máu ban đầu! Lỗi này khiến đối tượng không bao giờ mất máu dù code biên dịch hoàn toàn không báo lỗi.

---

### 2.2. Closure: Sự thật phía sau biểu thức Lambda

Biểu thức Lambda (`() => { ... }`) mang lại cú pháp ngắn gọn, nhưng là một nguồn rác ngầm liên tục nếu lập trình viên không nắm rõ cơ chế tạo Closure của Roslyn compiler.

#### Phân biệt Non-Capturing Lambda và Capturing Lambda:

- **Non-Capturing Lambda:** Nếu biểu thức lambda không truy cập bất kỳ biến cục bộ hay tham số nào của phương thức cha (ví dụ: `list.Find(x => x.IsAlive)`), trình biên dịch C# sẽ tự động tối ưu bằng cách tạo một static delegate duy nhất trong class nội bộ `<>c`. Delegate này được khởi tạo một lần và tái sử dụng cho toàn bộ các lần gọi sau (đạt 0 byte GC Alloc).
- **Capturing Lambda (Closure):** Khi lambda đọc hoặc ghi vào một biến cục bộ nằm ngoài phạm vi của nó (ví dụ: `int minHp = 20; var target = list.Find(x => x.CurrentHp <= minHp);`), trình biên dịch C# bắt buộc phải sinh ra một class ẩn (thường mang tên dạng `<>c__DisplayClass0_0`). Mỗi lần phương thức chứa đoạn code trên được thực thi trong `Update()`, một đối tượng `DisplayClass` mới toanh sẽ được `new` trên Managed Heap để lưu trữ trường `minHp`, đồng thời tạo thêm một instance delegate mới trỏ vào phương thức xử lý của class đó.
- **Bẫy capture biến instance (`this`):** Nhiều lập trình viên cho rằng chỉ cần không dùng biến cục bộ là an toàn. Tuy nhiên, nếu biểu thức lambda truy cập vào một trường dữ liệu của MonoBehaviour (ví dụ: `_targets.Find(t => t.Distance <= this.combatRadius)`), Roslyn compiler bắt buộc phải cấp phát một delegate instance mới `new Predicate<T>(this, IntPtr)` trên Heap ở mỗi frame để liên kết với con trỏ `this`.

#### Giải pháp triệt tiêu:

Trong các vòng lặp tần suất cao, tuyệt đối không dùng capturing lambda. Hãy thay thế bằng vòng lặp `for` duyệt index truyền thống, hoặc truyền state thông qua các API nhận struct context.

---

### 2.3. LINQ trong Game Loop: Sự tiện lợi phải trả giá đắt

LINQ (Language Integrated Query) là một công cụ xuất sắc để xử lý dữ liệu phức tạp trong Editor Tooling, Data Loading khi khởi động game, hoặc các tác vụ chạy 1 lần. Nhưng trong Game Loop (`Update`, [`FixedUpdate`](https://toanlb.dev/posts/tai-sao-khong-xu-ly-toan-bo-logic-trong-fixedupdate/), AI Tick), LINQ là nguyên nhân trực tiếp gây ra hiện tượng giật khựng khung hình.

Mỗi khi chúng ta gọi một chuỗi truy vấn như `var enemies = allTargets.Where(t => t.IsAlive).OrderBy(t => t.Distance).Take(3).ToList();` trong `Update`:

1. `Where()` cấp phát một đối tượng iterator state machine trên Managed Heap (`WhereEnumerableIterator<T>`).
2. Khởi tạo delegate cho predicate `t => t.IsAlive`.
3. `OrderBy()` cấp phát một đối tượng sắp xếp (`OrderedEnumerable<T>`) và mảng đệm nội bộ để lưu khóa sắp xếp.
4. Ép kiểu về `IEnumerable<T>` khiến vòng lặp `foreach` bọc struct enumerator hiệu năng cao của `List<T>` (`List<T>.Enumerator`) thành interface `IEnumerator<T>`, gây ra một cú boxing struct trên heap.
5. `ToList()` cấp phát một danh sách `List<T>` mới toanh trên heap.

#### Giải pháp triệt tiêu:

Chuyển đổi các câu truy vấn LINQ sang vòng lặp `for` với mảng đệm cấp phát sẵn (NonAlloc Buffer) và sử dụng các thuật toán sắp xếp in-place (như Insertion Sort cho mảng nhỏ) để đạt 0 byte rác bộ nhớ.

---

### 2.4. String Immutability và cái bẫy Native Engine Binding

`System.String` trong C# là một Reference Type bất biến (immutable). Bất kỳ thao tác nối chuỗi bằng toán tử `+`, gọi `int.ToString()`, hay `string.Replace()` đều tạo ra các chuỗi mới trên Managed Heap.

#### Hai cạm bẫy chuỗi điển hình trong Unity:

1. **Cập nhật chuỗi UI trong `Update`:** Lệnh `uiText.text = "Score: " + score;` với toán tử `+` thực chất là lời gọi `string.Concat(string, object)`. Lệnh này vừa box biến `score` từ `int` sang `object`, vừa cấp phát một `string` mới trên Heap mỗi frame.
2. **So sánh Tag bằng `gameObject.tag == "Boss"`:** Property getter `gameObject.tag` kết nối xuống mã nguồn C++ của engine. Để trả về giá trị cho C#, engine buộc phải cấp phát một chuỗi C# mới trên Managed Heap và copy dữ liệu từ native sang. Cơ chế này áp dụng cho toàn bộ các thuộc tính native trả về chuỗi hoặc mảng trong Unity: `gameObject.name`, `transform.name`, hay `Input.touches` trong hệ thống Input cũ đều âm thầm cấp phát bộ nhớ Managed Heap mỗi khi truy cập trong vòng lặp Game Loop. Ngược lại, khi gọi: `gameObject.CompareTag("Boss")` Engine truyền con trỏ chuỗi `"Boss"` xuống tầng C++ và so sánh trực tiếp giá trị hash nội bộ, đạt **0 bytes GC Alloc**.

---

## 3. Code C# thực tế: So sánh Naive Implementation và Zero-Alloc Refactoring

Để hiểu rõ sự khác biệt giữa thói quen viết tiện tay ban đầu và kiến trúc tối ưu, chúng ta hãy đặt bài toán vào một phân cảnh chiến đấu thực tế: Một tựa game Action RPG trên thiết bị di động với mật độ từ 50 đến 100 quái vật cùng hiện diện trong đấu trường (arena). Mỗi frame trong `Update()`, hệ thống radar và tính toán chiến đấu phải liên tục quét tìm các mục tiêu còn sống trong tầm đánh, phân loại quái vật có lượng máu nguy cấp, và áp dụng sát thương.

Trong ngân sách khung hình nghiêm ngặt của chuẩn 60 FPS (16.6 mili-giây cho toàn bộ render, physics và gameplay script), ngân sách cấp phát bộ nhớ Managed Heap cho logic combat này bắt buộc phải đạt đúng **0 bytes GC Alloc** để ngăn chặn hoàn toàn các đợt GC Spike định kỳ.

Đầu tiên là các cấu trúc dữ liệu nền tảng:

```csharp
using System;

public interface IDamageable
{
    int CurrentHp { get; }
    void ApplyDamage(int amount);
}

public readonly struct DamagePayload
{
    public int Amount { get; }
    public int SourceId { get; }

    public DamagePayload(int amount, int sourceId)
    {
        Amount = amount;
        SourceId = sourceId;
    }
}

public struct CombatTargetData : IDamageable
{
    public int Id;
    public int CurrentHp { get; set; }
    public float Distance;
    public bool IsAlive => CurrentHp > 0;

    public CombatTargetData(int id, int hp, float distance)
    {
        Id = id;
        CurrentHp = hp;
        Distance = distance;
    }

    public void ApplyDamage(int amount)
    {
        CurrentHp = Math.Max(0, CurrentHp - amount);
    }
}
```

### 3.1. Naive Implementation: Bốn cạm bẫy rác ngầm chạy trong Update

Dưới đây là đoạn code viết theo thói quen tiện tay, nhìn bề ngoài rất ngắn gọn và không có từ khóa `new` nào trong thân hàm:

```csharp
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

public class NaiveCombatProcessor : MonoBehaviour
{
    [SerializeField] private float combatRadius = 20f;
    [SerializeField] private int minHpFilter = 50;
    private readonly List<CombatTargetData> _targets = new();

    public string CombatStatusReport { get; private set; }

    private void Update()
    {
        ExecuteCombatCycle(combatRadius, minHpFilter);
    }

    public void ExecuteCombatCycle(float maxRadius, int hpThreshold)
    {
        // Cạm bẫy 1: Boxing khi truyền struct vào interface không có generic constraint
        for (int i = 0; i < _targets.Count; i++)
        {
            var target = _targets[i];
            DamageTargetViaInterface(target, new DamagePayload(25, 999));
        }

        // Cạm bẫy 2: Lambda Closure - capture biến local 'hpThreshold' tạo DisplayClass trên Heap
        var criticalTarget = _targets.Find(t => t.CurrentHp <= hpThreshold);

        // Cạm bẫy 3: LINQ trong Game Loop - tạo Iterator objects, delegate và boxing Enumerator
        var priorityEnemies = _targets
            .Where(t => t.IsAlive)
            .OrderBy(t => t.Distance)
            .Take(3)
            .ToList();

        // Cạm bẫy 4: String Immutability và string.Concat tạo chuỗi mới trên Heap mỗi frame
        CombatStatusReport = "Active: " + priorityEnemies.Count + " | Critical: " + criticalTarget.Id;
    }

    private void DamageTargetViaInterface(IDamageable damageable, DamagePayload payload)
    {
        // Ép kiểu struct sang interface IDamageable gây boxing lên Managed Heap
        // Đồng thời biến đổi giá trị bị nuốt chửng trên bản clone tạm bợ
        damageable.ApplyDamage(payload.Amount);
    }
}
```

### 3.2. Refactoring: Zero-Alloc Architecture

Để triệt tiêu hoàn toàn rác bộ nhớ, chúng ta tái cấu trúc lớp xử lý chiến đấu theo các nguyên tắc chuẩn mực:

- Áp dụng Generic Type Constraint `where T : struct, IDamageable` để engine phát ra chỉ thị `constrained. callvirt`, loại bỏ hoàn toàn boxing và hiện tượng mutation clone.
- Cung cấp overload tự động khai thác mảng đệm nội bộ `_queryBuffer` hoặc tiếp nhận buffer ngoài linh hoạt.
- Thay thế Lambda Closure và LINQ bằng vòng lặp `for` trên mảng đệm cấp phát sẵn.
- Sử dụng thuật toán Insertion Sort in-place cho các mảng nhỏ (N < 32), không cấp phát thêm bất kỳ đối tượng trung gian nào.

```csharp
using System.Collections.Generic;

public class ZeroAllocCombatProcessor
{
    private readonly CombatTargetData[] _queryBuffer;
    private int _lastProcessedCount;

    public int LastProcessedCount => _lastProcessedCount;

    public ZeroAllocCombatProcessor(int maxCapacity = 32)
    {
        _queryBuffer = new CombatTargetData[maxCapacity];
    }

    // Khắc phục Cạm bẫy 1 (Boxing): Dùng generic constraint 'where T : struct, IDamageable'
    public void DamageTargetNonAlloc<T>(ref T target, in DamagePayload payload) where T : struct, IDamageable
    {
        target.ApplyDamage(payload.Amount);
    }

    // Overload tiện ích: Tận dụng buffer nội bộ cấp phát sẵn lúc khởi tạo
    public int FilterAndSelectTopTargetsNonAlloc(
        IReadOnlyList<CombatTargetData> pool,
        float maxDistance,
        int hpThreshold,
        out int criticalTargetId)
    {
        return FilterAndSelectTopTargetsNonAlloc(pool, _queryBuffer, maxDistance, hpThreshold, out criticalTargetId);
    }

    // Khắc phục Cạm bẫy 2 (Closure) & Cạm bẫy 3 (LINQ):
    // Thay thế toàn bộ LINQ và Lambda capture bằng vòng lặp for trên mảng đệm cấp phát sẵn
    public int FilterAndSelectTopTargetsNonAlloc(
        IReadOnlyList<CombatTargetData> pool,
        CombatTargetData[] outputBuffer,
        float maxDistance,
        int hpThreshold,
        out int criticalTargetId)
    {
        criticalTargetId = -1;
        if (pool == null || outputBuffer == null || outputBuffer.Length == 0)
        {
            return 0;
        }

        int matchCount = 0;
        int capacity = outputBuffer.Length;

        for (int i = 0; i < pool.Count; i++)
        {
            var target = pool[i];

            // Tìm mục tiêu nguy cấp mà không dùng Lambda capture
            if (criticalTargetId == -1 && target.CurrentHp <= hpThreshold)
            {
                criticalTargetId = target.Id;
            }

            // Lọc các mục tiêu còn sống trong tầm đánh mà không tạo Iterator
            if (target.IsAlive && target.Distance <= maxDistance)
            {
                outputBuffer[matchCount] = target;
                matchCount++;

                if (matchCount >= capacity)
                {
                    break;
                }
            }
        }

        // Sắp xếp in-place đơn giản theo khoảng cách trên buffer kết quả mà không gọi LINQ OrderBy
        SortBufferByDistanceNonAlloc(outputBuffer, matchCount);

        _lastProcessedCount = matchCount;
        return matchCount;
    }

    private static void SortBufferByDistanceNonAlloc(CombatTargetData[] buffer, int count)
    {
        // Thuật toán sắp xếp chèn (Insertion Sort) tối ưu cho mảng nhỏ (N < 32), 0 byte GC Alloc
        for (int i = 1; i < count; i++)
        {
            var key = buffer[i];
            int j = i - 1;
            while (j >= 0 && buffer[j].Distance > key.Distance)
            {
                buffer[j + 1] = buffer[j];
                j--;
            }
            buffer[j + 1] = key;
        }
    }
}
```

### 3.3. Kiểm chứng Logic và Đo lường GC Allocation qua NUnit

Để khẳng định giải pháp refactor hoạt động đúng logic nghiệp vụ và **đạt chính xác 0 byte cấp phát bộ nhớ**, bộ kiểm thử tự động `HiddenAllocBenchmarkTests` được thiết lập như sau:

```csharp
using System;
using System.Collections.Generic;
using NUnit.Framework;

[TestFixture]
public class HiddenAllocBenchmarkTests
{
    [Test]
    public void DamageTargetNonAlloc_WithStruct_ModifiesHpWithoutBoxing()
    {
        var processor = new ZeroAllocCombatProcessor();
        var target = new CombatTargetData(1, 100, 10f);
        var payload = new DamagePayload(35, 999);

        processor.DamageTargetNonAlloc(ref target, in payload);

        Assert.AreEqual(65, target.CurrentHp);
    }

    [Test]
    public void DamageTargetNonAlloc_AllocatesZeroBytesOnManagedHeap()
    {
        var processor = new ZeroAllocCombatProcessor();
        var target = new CombatTargetData(1, 100, 10f);
        var payload = new DamagePayload(20, 101);

        // Khởi động JIT compiler trước khi đo
        processor.DamageTargetNonAlloc(ref target, in payload);

        long beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
        processor.DamageTargetNonAlloc(ref target, in payload);
        long afterAlloc = GC.GetAllocatedBytesForCurrentThread();

        Assert.AreEqual(60, target.CurrentHp);
        Assert.AreEqual(0, afterAlloc - beforeAlloc, "DamageTargetNonAlloc với generic constraint phải đạt đúng 0 byte cấp phát trên Managed Heap!");
    }

    [Test]
    public void FilterAndSelectTopTargetsNonAlloc_InternalBufferOverload_WorksCorrectly()
    {
        var processor = new ZeroAllocCombatProcessor(8);
        var pool = new List<CombatTargetData>
        {
            new(1, 50, 5f),
            new(2, 80, 12f)
        };

        int count = processor.FilterAndSelectTopTargetsNonAlloc(pool, 10f, 60, out int critId);

        Assert.AreEqual(1, count);
        Assert.AreEqual(1, critId);
        Assert.AreEqual(1, processor.LastProcessedCount);
    }

    [Test]
    public void FilterAndSelectTopTargetsNonAlloc_SortsByDistanceAndFindsCritical()
    {
        var processor = new ZeroAllocCombatProcessor();
        var pool = new List<CombatTargetData>
        {
            new(101, 80, 25f), // Xa nhất
            new(102, 10, 5f),  // Gần nhất và dưới ngưỡng HP
            new(103, 0, 8f),   // Đã chết, bỏ qua
            new(104, 60, 12f)  // Ở giữa
        };

        var buffer = new CombatTargetData[4];
        int count = processor.FilterAndSelectTopTargetsNonAlloc(pool, buffer, 30f, 20, out int criticalId);

        Assert.AreEqual(3, count);
        Assert.AreEqual(102, criticalId);
        // Kiểm tra thứ tự sắp xếp theo khoảng cách tăng dần (5f -> 12f -> 25f)
        Assert.AreEqual(102, buffer[0].Id);
        Assert.AreEqual(104, buffer[1].Id);
        Assert.AreEqual(101, buffer[2].Id);
    }

    [Test]
    public void FilterAndSelectTopTargetsNonAlloc_AllocatesZeroBytesOnManagedHeap()
    {
        var processor = new ZeroAllocCombatProcessor();
        var pool = new List<CombatTargetData>
        {
            new(1, 100, 10f),
            new(2, 50, 5f),
            new(3, 20, 15f),
            new(4, 0, 2f),
            new(5, 75, 8f)
        };
        var buffer = new CombatTargetData[4];

        // Khởi động JIT compiler và nạp phương thức vào bộ nhớ trước khi đo
        processor.FilterAndSelectTopTargetsNonAlloc(pool, buffer, 20f, 30, out _);

        long beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
        int count = processor.FilterAndSelectTopTargetsNonAlloc(pool, buffer, 20f, 30, out int criticalId);
        long afterAlloc = GC.GetAllocatedBytesForCurrentThread();

        Assert.AreEqual(4, count);
        Assert.AreEqual(3, criticalId);
        Assert.AreEqual(0, afterAlloc - beforeAlloc, "Thuật toán lọc và sắp xếp NonAlloc phải đạt đúng 0 byte cấp phát trên Managed Heap!");
    }

    [Test]
    public void FilterAndSelectTopTargetsNonAlloc_WhenBufferSmallerThanPool_ClampsSafely()
    {
        var processor = new ZeroAllocCombatProcessor();
        var pool = new List<CombatTargetData>
        {
            new(1, 100, 2f),
            new(2, 100, 3f),
            new(3, 100, 4f)
        };
        var smallBuffer = new CombatTargetData[2];

        int count = processor.FilterAndSelectTopTargetsNonAlloc(pool, smallBuffer, 10f, 10, out _);

        Assert.AreEqual(2, count);
        Assert.AreEqual(1, smallBuffer[0].Id);
        Assert.AreEqual(2, smallBuffer[1].Id);
    }

    [Test]
    public void FilterAndSelectTopTargetsNonAlloc_NullOrEmptyInputs_ReturnsZero()
    {
        var processor = new ZeroAllocCombatProcessor();
        var buffer = new CombatTargetData[4];

        Assert.AreEqual(0, processor.FilterAndSelectTopTargetsNonAlloc(null, buffer, 10f, 10, out int crit1));
        Assert.AreEqual(-1, crit1);
        Assert.AreEqual(0, processor.FilterAndSelectTopTargetsNonAlloc(new List<CombatTargetData>(), null, 10f, 10, out int crit2));
        Assert.AreEqual(-1, crit2);
    }
}
```

---

## 4. Bảng phân tích Đánh đổi Kỹ thuật (Engineering Trade-offs)

Tối ưu hóa hiệu năng luôn đi kèm những đánh đổi cụ thể. Không nên bài trừ cực đoan các tính năng tiện lợi của C#, mà cần đặt chúng vào đúng ngữ cảnh:

| Kỹ thuật / Giải pháp | Lợi ích (Ưu điểm) | Chi phí đánh đổi (Trade-offs & Hạn chế) | Ngữ cảnh khuyến nghị |
| --- | --- | --- | --- |
| **Generic Constraints (`where T : struct`)** | Triệt tiêu 100% chi phí Boxing; gọi hàm trực tiếp trên stack CPU; tránh lỗi mutation clone. | Tăng nhẹ kích thước mã nhị phân (Code Bloat trên IL2CPP khi chuyên biệt hóa nhiều kiểu `T`); cú pháp phương thức phức tạp hơn. | Bắt buộc cho các interface hệ thống cốt lõi (Combat, Damage, Event Bus) chạy mỗi frame. |
| **Index Loop & NonAlloc Buffer** | 0 bytes GC Alloc; tận dụng CPU Data Cache nhờ dữ liệu nằm liên tục trong mảng. | Giới hạn dung lượng cố định (`capacity`), nếu quái vật vượt quá buffer cần cơ chế clamp an toàn; code dài hơn cú pháp 1 dòng của LINQ. | Bắt buộc trong `Update`, `FixedUpdate`, AI Pathfinding, Combat Detection. |
| **LINQ & Lambda Expressions** | Cú pháp ngắn gọn, dễ đọc, tăng tốc độ phát triển tính năng và dễ bảo trì. | Cấp phát hàng loạt Iterator, Delegate và boxing Enumerator trên Managed Heap. | Rất tốt cho Tooling trong Unity Editor, Setup dữ liệu ban đầu khi load scene, hoặc các hệ thống chỉ chạy 1 lần. |
| **`CompareTag` & TextMeshPro `SetText`** | Không cấp phát chuỗi trung gian trên Managed Heap; so sánh nhanh ở tầng native C++. | Đòi hỏi sử dụng đúng API của thư viện thay vì toán tử ghép chuỗi `+` quen thuộc. | Bắt buộc cho toàn bộ UI HUD cập nhật theo thời gian thực và kiểm tra tag va chạm vật lý. |

---

## 5. Đúc kết thực tế

Tối ưu hóa bộ nhớ trong Unity không đồng nghĩa với việc cấm tiệt các tính năng hiện đại của ngôn ngữ C#. Đó là sự phân định ranh giới rõ ràng giữa hai vùng mã nguồn:

1. **Vùng Cold Path (chạy 1 lần hoặc tần suất thấp):** Khởi tạo màn chơi, đọc config, Tooling trong Editor, mở đóng Menu UI. Tại đây, ưu tiên hàng đầu là code ngắn gọn, dễ đọc và tốc độ hoàn thành tính năng. Sử dụng LINQ và Lambda thoải mái.
2. **Vùng Hot Path (vòng lặp 60 FPS):** `Update()`, `FixedUpdate()`, mô phỏng vật lý, thuật toán dò đường, và tính toán sát thương combat. Tại đây, kỷ luật kỹ thuật phải tuyệt đối: nói không với Boxing, loại bỏ Lambda Closure, thay thế LINQ bằng mảng đệm tái sử dụng, và kiểm soát chặt chẽ việc tạo chuỗi.

Trong dự án thực tế của đội ngũ kỹ thuật, cạm bẫy rác ngầm nào từng khiến hệ thống bị sụt giảm FPS nghiêm trọng nhất và mất nhiều thời gian truy vết nhất trên Profiler?
