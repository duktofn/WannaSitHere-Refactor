---
title: "Dùng Struct để tránh GC Alloc: Liệu mình có đang xả một đống rác vào Profiler?"
url: https://toanlb.dev/posts/dung-struct-de-tranh-gc-alloc-xa-rac-profiler/
date: 2026-10-25
reading_time: "~14 phút đọc"
tags: [memory-garbage-collection]
---

# Dùng Struct để tránh GC Alloc: Liệu mình có đang xả một đống rác vào Profiler?

> Nguồn: https://toanlb.dev/posts/dung-struct-de-tranh-gc-alloc-xa-rac-profiler/  
> Ngày đăng: 25 Oct, 2026 • ~14 phút đọc

Khi tối ưu hóa hiệu năng và giải quyết bài toán giật khung hình trên thiết bị di động, nhiều anh em lập trình viên Unity thường truyền tai nhau một kinh nghiệm tưởng chừng như chân lý: *“Cứ chuyển hết data model từ Class sang Struct đi. Struct là Value Type nằm trên Stack nên chắc chắn đạt 100% Zero GC Alloc!”*.

Thế nhưng, sau nhiều ngày hì hục refactor toàn bộ dữ liệu chiến đấu, thông số đạn bay hay trạng thái nhân vật từ Class sang Struct, mở Unity Profiler lên kiểm tra lại: cột `GC Alloc` trong `Update` không những không về 0 mà còn nhảy đỏ lòm vài chục KB mỗi frame. Tệ hơn nữa, frame rate tổng thể còn tụt giảm rõ rệt vì CPU bị nghẽn ở những hàm sao chép bộ nhớ tưởng như vô hại.

Tại sao lại có nghịch lý này? Bản chất của Struct trong môi trường thực thi CLR và IL2CPP của Unity hoạt động như thế nào? Bài viết này sẽ mổ xẻ tường tận cơ chế phân bổ bộ nhớ của Struct, chỉ ra 4 cái bẫy xả rác ngầm phổ biến nhất, và phân tích bài toán đánh đổi giữa chi phí copy tham trị (Pass-by-value) với lợi thế bộ nhớ đệm (Cache Locality).

---

## 1. Giải ảo lầm tưởng: Struct có thực sự luôn nằm trên Stack?

Một trong những hiểu lầm kinh điển nhất của lập trình viên C# là đồng nhất khái niệm **Value Type** với việc **luôn nằm trên Stack**.

Trong kiến trúc bộ nhớ của .NET runtime và Unity IL2CPP, vị trí thực tế của một Struct phụ thuộc hoàn toàn vào **ngữ cảnh khai báo và quyền sở hữu (Allocation Context)**:

```mermaid
flowchart TD
    subgraph S1["1. Biến cục bộ trong hàm"]
        L1["Local Struct<br/>(Hàm Update / Calculate)"] -->|"Cấp phát trực tiếp"| StackMem["Stack Memory<br/>(Tự giải phóng khi thoát Scope)"]
    end

    subgraph S2["2. Field bên trong Class"]
        F1["Struct Field<br/>(Nằm trong MonoBehaviour / Class)"] -->|"Nằm bên trong Object"| HeapMem1["Managed Heap<br/>(Cùng vòng đời với Class cha)"]
    end

    subgraph S3["3. Mảng Struct liên tục"]
        A1["Mảng MyStruct[]<br/>(Array là Reference Type)"] -->|"Mảng nằm trên Heap"| HeapMem2["Managed Heap<br/>(Dữ liệu xếp liền kề Contiguous)"]
    end
```

- **Biến cục bộ trong method:** Được cấp phát trực tiếp trên Stack của CPU. Khi thực thi xong hàm, con trỏ Stack Pointer lùi về vị trí cũ và giải phóng ô nhớ ngay lập tức mà không cần Garbage Collector can thiệp.
- **Field nằm trong một Class hoặc MonoBehaviour:** Do bản thân Class là Reference Type nằm trên [Managed Heap](https://toanlb.dev/posts/tai-sao-gc-da-thu-gom-nhung-ram-khong-giam-heap-fragmentation/), toàn bộ các field kiểu Struct bên trong nó cũng nằm trực tiếp trên Managed Heap (bên trong khối nhớ của instance Class đó).
- **Phần tử trong mảng `MyStruct[]`:** Bản thân mảng trong C# là một Reference Type. Vì vậy, mảng Struct vẫn nằm trên Managed Heap. Điểm khác biệt mấu chốt so với mảng Class là các Struct được xếp liên tục, kế tiếp nhau trong một khối nhớ duy nhất thay vì phân mảnh khắp nơi.

Như vậy, Struct tự nó không đảm bảo việc không dính dáng đến Managed Heap. Nghiêm trọng hơn, nếu sử dụng không đúng quy tắc, Struct sẽ âm thầm bị bọc ngược lên Heap thông qua cơ chế Boxing.

---

## 2. Sơ đồ 4 cái bẫy khiến Struct âm thầm xả rác vào Profiler

Trước khi đi sâu vào chi tiết kỹ thuật, chúng ta cùng nhìn tổng quan 4 cơ chế biến Struct thành nguồn rác ngầm trong vòng lặp game:

```mermaid
flowchart LR
    subgraph BoxingGroup["Nhóm Boxing Lên Heap"]
        T1["<b>1. Ép sang Interface / Object</b><br/>• Gọi qua biến Interface<br/>• Thiếu Generic Constraint"]
        T2["<b>2. Thiếu IEquatable&lt;T&gt;</b><br/>• Gọi Equals mặc định<br/>• System.ValueType dùng Reflection"]
        T3["<b>3. Struct làm Key Dictionary</b><br/>• Dictionary&lt;MyStruct, T&gt;<br/>• Fallback EqualityComparer.Default"]
    end

    subgraph ClosureGroup["Nhóm Scope Capture"]
        T4["<b>4. Lambda / Closure</b><br/>• Bắt Struct vào Callback<br/>• Sinh DisplayClass trên Heap"]
    end

    BoxingGroup --> ClosureGroup
```

---

## 3. Mổ xẻ 4 cái bẫy dưới góc nhìn CLR và IL2CPP

### 3.1. Bẫy 1: Boxing khi ép Struct sang Interface hoặc System.Object

Giả sử trong hệ thống chiến đấu, chúng ta định nghĩa interface `IDamageReceiver` và struct `HeroReceiver`. Khi viết hàm xử lý nhận sát thương nhận tham số `IDamageReceiver target`:

Khi truyền `HeroReceiver` (Value Type) vào tham số `IDamageReceiver target` (Reference Type), runtime của Unity buộc phải thực hiện thao tác **Boxing**:

1. Cấp phát một ô nhớ mới trên Managed Heap có dung lượng bằng kích thước của Struct cộng thêm 16 bytes quản lý đối tượng (Method Table Pointer và Sync Block Index trên nền tảng 64-bit).
2. Sao chép toàn bộ các byte của Struct từ Stack lên vùng nhớ Heap đó.
3. Khi gọi hàm trên biến interface, nó thực thi trên bản sao đã bị Box trên Heap. Biến gốc trên Stack không hề bị thay đổi máu, vừa sinh rác GC vừa tạo ra bug logic sai lệch dữ liệu.

**Giải pháp triệt để:** Sử dụng **Generic Constraint** dạng `where T : struct, IDamageReceiver`. Với cú pháp này, trình biên dịch Roslyn và IL2CPP sẽ sinh ra mã chuyên biệt hóa (specialized method) dành riêng cho struct `T`. Lời gọi hàm được thực thi trực tiếp không qua bảng ảo interface, đạt chính xác 0 byte GC Alloc và biến `target` được cập nhật trực tiếp tại chỗ.

---

### 3.2. Bẫy 2: Quên override Equals, GetHashCode và thiếu IEquatable<T>

Khi so sánh hai Struct bằng hàm `Equals()` mà Struct không override các hàm so sánh, runtime sẽ gọi hàm `System.ValueType.Equals` mặc định.

Bên dưới tầng mã nguồn của .NET Core / Mono runtime, `System.ValueType.Equals` sử dụng **Reflection** để duyệt qua từng field của Struct nhằm so sánh dữ liệu byte. Quá trình Reflection này vừa tiêu tốn chu kỳ CPU, vừa ép kiểu Struct về `System.Object`, sinh ra Boxing Allocations liên tục mỗi khi gọi so sánh trong vòng lặp game.

**Giải pháp triệt để:** Bắt buộc Struct phải implement interface `IEquatable<T>`, override đầy đủ `Equals(object)`, `GetHashCode()`, `ToString()` và nạp chồng toán tử `==`, `!=`. Khi có `IEquatable<T>`, lệnh so sánh gọi thẳng vào method strongly-typed, không Reflection, không Boxing, tốc độ so sánh đạt tối đa.

---

### 3.3. Bẫy 3: Struct làm Key trong Dictionary hoặc HashSet

Rất nhiều hệ thống inventory hoặc cache tài nguyên sử dụng Struct làm Key: `Dictionary<ItemCoord, InventorySlot>`.

Nếu struct `ItemCoord` không implement `IEquatable<ItemCoord>`, class `Dictionary` sẽ sử dụng bộ so sánh mặc định `EqualityComparer<ItemCoord>.Default`. Bộ so sánh này nhận diện `ItemCoord` là struct thông thường và fallback về các lời gọi `ValueType.Equals` và `ValueType.GetHashCode`.

Hệ quả là: mỗi lần gọi `TryGetValue()` hay `ContainsKey()` trong vòng lặp `Update`, Profiler sẽ ghi nhận hàng loạt đợt Boxing Allocation chỉ để tính hash code và so sánh Key.

**Giải pháp:** Implement `IEquatable<T>` cho Struct Key, hoặc truyền một custom `IEqualityComparer<T>` vào constructor của Dictionary khi khởi tạo.

---

### 3.4. Bẫy 4: Struct bị Capture trong Lambda và Closure

Đây là cái bẫy thường gặp khi anh em gắn logic xử lý sự kiện hoặc callback.

Khi một biến cục bộ (kể cả Value Type như Struct) bị sử dụng bên trong một biểu thức Lambda, trình biên dịch C# bắt buộc phải tạo ra một class ẩn danh gọi là **Display Class** trên Managed Heap để lưu trữ ngữ cảnh biến đó.

Toàn bộ dữ liệu của Struct sẽ bị copy vào field của Display Class nằm trên Heap. Nếu việc đăng ký callback hay lặp delegate này diễn ra thường xuyên trong gameplay, lượng rác từ Display Class sẽ tích tụ nhanh chóng và kích hoạt GC Collection.

---

## 4. Khi nào Struct làm chậm hơn Class? Bài toán Pass-by-value và Defensive Copy

Nhiều lập trình viên chỉ chăm chăm nhìn vào chỉ số GC Alloc mà quên mất một đặc tính cốt lõi: **Struct là Pass-by-value (truyền theo bản sao)**.

Mỗi khi chúng ta truyền một Struct vào tham số của một hàm, hoặc gán Struct này cho một Struct khác, toàn bộ các byte dữ liệu trong bộ nhớ của nó sẽ được sao chép sang vị trí mới:

```mermaid
flowchart LR
    subgraph SmallStruct["Small Struct (16 bytes)"]
        S1["Vector3 (12 bytes)<br/>X, Y, Z"] -->|"Copy qua Register"| CPU1["CPU Fast Register<br/>Chi phí ~1 chu kỳ lệnh"]
    end

    subgraph BigStruct["Big Struct (128 bytes)"]
        B1["DamagePacket (128 bytes)<br/>16 fields chỉ số"] -->|"memcpy trên Stack"| CPU2["Stack Memory Copy<br/>Nghẽn băng thông L1 Cache"]
    end
```

### Quy tắc kích thước vàng (The 16-byte Rule)

- **Struct nhỏ (dưới hoặc bằng 16 bytes):** Ví dụ `Vector2`, `Vector3`, `Quaternion`, hoặc struct chứa 2 đến 3 biến số nguyên. CPU có thể nạp toàn bộ dữ liệu vào các thanh ghi (registers) và sao chép chỉ trong 1 đến 2 chu kỳ lệnh. Ở kích thước này, Struct nhanh hơn Class rất nhiều vì không tốn con trỏ tham chiếu 8 bytes.
- **Struct lớn (trên 32 đến 64 bytes):** Một struct chứa hàng chục field thông số combat (máu, giáp, kháng phép, tỉ lệ bạo kích, tốc độ đánh, danh hiệu). Mỗi lần gọi hàm truyền tham số, CPU phải thực hiện lệnh sao chép toàn bộ khối byte đó trên Stack. Nếu trong vòng lặp `Update` có hàng nghìn quái vật gọi các hàm tính toán này, chi phí sao chép bộ nhớ sẽ làm quá tải băng thông CPU. Trong khi đó, Class chỉ tốn đúng 8 bytes để truyền con trỏ.

### Cạm bẫy Defensive Copy của từ khóa `in`

Để giải quyết bài toán copy struct lớn, C# 7.2 giới thiệu từ khóa `in` để truyền tham chiếu chỉ đọc (pass-by-reference read-only).

Nhưng hãy lưu ý: nếu struct lớn **không được khai báo là `readonly struct`**, trình biên dịch C# không có cách nào biết được hàm tính toán bên trong có làm thay đổi dữ liệu của struct hay không.

Để đảm bảo tính bất biến của tham số `in`, trình biên dịch Roslyn sẽ âm thầm tạo ra một **bản sao phòng thủ (Defensive Copy)** của struct trên Stack trước mỗi lời gọi method. Kết quả là: chúng ta dùng `in` để tránh copy, nhưng compiler lại tự động copy thêm một bản nữa ngầm bên dưới!

**Giải pháp:** Luôn luôn kết hợp từ khóa `in` với **`readonly struct`**. Khi struct được đánh dấu `readonly struct`, trình biên dịch đảm bảo toàn bộ các method bên trong không bao giờ làm thay đổi trạng thái, triệt tiêu 100% việc tạo Defensive Copy.

---

## 5. Lợi ích thực sự của Struct: Cache Locality và Data-Oriented Design

Vậy khi nào việc dùng Struct thực sự mang lại giá trị vượt trội so với Class? Câu trả lời nằm ở **Bộ nhớ liền kề (Contiguous Memory)** và **Hiệu quả của bộ nhớ đệm CPU (Cache Locality)**:

```mermaid
flowchart TD
    subgraph ClassArray["Mảng MyClass[]: Pointer Chasing (Phân mảnh)"]
        CA["Array Con Trỏ [Heap]"] --> P1["Object 1 [Heap Address 0x1A00]"]
        CA --> P2["Object 2 [Heap Address 0x8F40]"]
        CA --> P3["Object 3 [Heap Address 0x3C10]"]
    end

    subgraph StructArray["Mảng MyStruct[]: Contiguous Memory (Liền kề)"]
        SA["Khối nhớ liên tục [Heap]: [Struct 0][Struct 1][Struct 2][Struct 3]"]
        SA -->|"Nạp trọn 64B Cache Line"| L1["L1/L2 CPU Cache Hit Tối Đa"]
    end
```

- **Mảng `MyClass[]`:** Mảng chỉ chứa các con trỏ trỏ đến các địa chỉ ngẫu nhiên trên Managed Heap. Khi CPU lặp qua từng phần tử, nó phải nhảy tới từng ô nhớ xa lạ (hiện tượng **Pointer Chasing**). Việc này làm phát sinh Cache Miss liên tục, buộc CPU phải tạm dừng chu kỳ để chờ nạp dữ liệu từ RAM chính (chậm gấp hàng trăm lần so với Cache L1/L2).
- **Mảng `MyStruct[]`:** Toàn bộ dữ liệu của các struct nằm sát vách nhau trong một khối nhớ phẳng duy nhất. Khi CPU truy cập phần tử thứ nhất, phần cứng tự động nạp cả một khối Cache Line (thường là 64 bytes) chứa luôn các phần tử tiếp theo vào bộ nhớ đệm. Tốc độ duyệt mảng tăng từ 3x đến 10x. Đây chính là nền tảng triết lý của Data-Oriented Technology Stack (DOTS) và Unity ECS.

---

## 6. Code C# chuẩn mực: Từ dính bẫy đến kiến trúc Zero Alloc

Dưới đây là ví dụ thực tế trong hệ thống tính toán va chạm và sát thương RPG. Toàn bộ logic được thiết kế để kiểm chứng độc lập và đạt chuẩn 0 byte GC Alloc.

### 6.1. Thiết kế Struct và Interface chuẩn mực

```csharp
using System;
using UnityEngine;

// Interface xử lý nhận sát thương
public interface ICombatReceiver
{
    int CurrentHp { get; }
    void ReceiveDamage(int amount);
}

// 1. Khai báo readonly struct: triệt tiêu Defensive Copy khi dùng với tham số 'in'
// 2. Implement IEquatable<T>: triệt tiêu Reflection và Boxing khi so sánh Equals hoặc làm Key Dictionary
public readonly struct CombatHitData : IEquatable<CombatHitData>
{
    public readonly int HitId;
    public readonly int AttackerId;
    public readonly int BaseDamage;
    public readonly float CritMultiplier;
    public readonly Vector3 HitPoint;

    public CombatHitData(int hitId, int attackerId, int baseDamage, float critMultiplier, Vector3 hitPoint)
    {
        HitId = hitId;
        AttackerId = attackerId;
        BaseDamage = baseDamage;
        CritMultiplier = critMultiplier;
        HitPoint = hitPoint;
    }

    public int CalculateFinalDamage()
    {
        return Mathf.RoundToInt(BaseDamage * Mathf.Max(1f, CritMultiplier));
    }

    public bool Equals(CombatHitData other)
    {
        return HitId == other.HitId &&
               AttackerId == other.AttackerId &&
               BaseDamage == other.BaseDamage &&
               Mathf.Approximately(CritMultiplier, other.CritMultiplier) &&
               HitPoint == other.HitPoint;
    }

    public override bool Equals(object obj)
    {
        return obj is CombatHitData other && Equals(other);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(HitId, AttackerId, BaseDamage, CritMultiplier, HitPoint);
    }

    public static bool operator ==(CombatHitData left, CombatHitData right) => left.Equals(right);
    public static bool operator !=(CombatHitData left, CombatHitData right) => !left.Equals(right);
}

// Struct đại diện trạng thái mục tiêu
public struct TargetCombatState : ICombatReceiver
{
    public int CurrentHp { get; private set; }

    public TargetCombatState(int initialHp)
    {
        CurrentHp = initialHp;
    }

    public void ReceiveDamage(int amount)
    {
        CurrentHp = Mathf.Max(0, CurrentHp - amount);
    }
}
```

### 6.2. Bộ xử lý chiến đấu tối ưu Zero GC Alloc

```csharp
public static class ZeroAllocCombatEngine
{
    // Generic constraint 'where T : struct, ICombatReceiver' -> Triệt tiêu Boxing khi gọi Interface
    // Tham số 'in CombatHitData hit' -> Truyền tham chiếu chỉ đọc, không tốn chi phí copy toàn bộ struct
    public static int ExecuteHit<T>(ref T receiver, in CombatHitData hit) where T : struct, ICombatReceiver
    {
        int finalDamage = hit.CalculateFinalDamage();
        receiver.ReceiveDamage(finalDamage);
        return finalDamage;
    }
}
```

### 6.3. Bộ kiểm chứng Unit Test bằng NUnit

Toàn bộ logic trên được kiểm thử với các kịch bản đo lường trực tiếp lượng cấp phát bộ nhớ trên Managed Heap:

```csharp
using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

[TestFixture]
public class StructAllocationTests
{
    [Test]
    public void ExecuteHit_ModifiesTargetHp_Accurately()
    {
        var target = new TargetCombatState(100);
        var hit = new CombatHitData(1, 10, 30, 1.5f, Vector3.zero);

        int damageDealt = ZeroAllocCombatEngine.ExecuteHit(ref target, in hit);

        Assert.AreEqual(45, damageDealt);
        Assert.AreEqual(55, target.CurrentHp);
    }

    [Test]
    public void ExecuteHit_WithGenericConstraint_AllocatesZeroBytesOnManagedHeap()
    {
        var target = new TargetCombatState(200);
        var hit = new CombatHitData(2, 10, 20, 1.0f, Vector3.up);

        // Chạy khởi động trước để JIT biên dịch
        ZeroAllocCombatEngine.ExecuteHit(ref target, in hit);

        long beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
        ZeroAllocCombatEngine.ExecuteHit(ref target, in hit);
        long afterAlloc = GC.GetAllocatedBytesForCurrentThread();

        Assert.AreEqual(0, afterAlloc - beforeAlloc, "ExecuteHit với generic constraint phải đạt đúng 0 byte cấp phát trên Managed Heap!");
    }

    [Test]
    public void CombatHitData_IEquatable_PreventsBoxingAndEnsuresCorrectEquality()
    {
        var hitA = new CombatHitData(1, 10, 50, 1.2f, new Vector3(1, 2, 3));
        var hitB = new CombatHitData(1, 10, 50, 1.2f, new Vector3(1, 2, 3));
        var hitC = new CombatHitData(2, 10, 50, 1.2f, new Vector3(1, 2, 3));

        Assert.IsTrue(hitA == hitB);
        Assert.IsTrue(hitA.Equals(hitB));
        Assert.IsFalse(hitA == hitC);
        Assert.AreEqual(hitA.GetHashCode(), hitB.GetHashCode());
    }

    [Test]
    public void DictionaryKey_WithIEquatableStruct_AllocatesZeroBytesOnLookup()
    {
        var hitDict = new Dictionary<CombatHitData, int>();
        var hit = new CombatHitData(99, 101, 100, 2.0f, Vector3.zero);
        hitDict[hit] = 1;

        // Khởi động JIT
        hitDict.TryGetValue(hit, out _);

        long beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
        bool found = hitDict.TryGetValue(hit, out int value);
        long afterAlloc = GC.GetAllocatedBytesForCurrentThread();

        Assert.IsTrue(found);
        Assert.AreEqual(1, value);
        Assert.AreEqual(0, afterAlloc - beforeAlloc, "Tra cứu Dictionary với Key là struct có IEquatable phải đạt 0 byte GC Alloc!");
    }
}
```

---

## 7. Bảng so sánh Trade-off: Struct vs Class trong Unity

Không có một cấu trúc dữ liệu nào là vạn năng. Việc chọn Struct hay Class là bài toán cân nhắc kỹ lưỡng giữa các yếu tố kỹ thuật:

| Tiêu chí | Struct (Value Type) | Class (Reference Type) |
| --- | --- | --- |
| **Vị trí bộ nhớ mặc định** | Stack (nếu cục bộ) hoặc nằm trong Container | Luôn nằm trên Managed Heap |
| **Chi phí thu gom rác** | Không tốn GC nếu tránh được Boxing | Tạo áp lực lên GC khi tạo mới liên tục |
| **Hành vi gán & truyền tham số** | Pass-by-value (sao chép toàn bộ byte dữ liệu) | Pass-by-reference (chỉ sao chép con trỏ 8 bytes) |
| **Kích thước lý tưởng** | Nhỏ, thường dưới hoặc bằng 16 bytes | Tùy ý, phù hợp cho các object lớn phức tạp |
| **Cách truyền tối ưu cho struct lớn** | Bắt buộc dùng `in` kết hợp `readonly struct` | Truyền bình thường qua tham chiếu |
| **Sắp xếp bộ nhớ trong Mảng** | Contiguous Memory (liền kề, Cache Hit cao) | Pointer Chasing (phân tán, dễ Cache Miss) |
| **Kế thừa & Đa hình** | Không hỗ trợ kế thừa, đa hình qua Generic | Hỗ trợ kế thừa, Virtual method, Interface linh hoạt |
| **Nguy cơ lỗi tiềm ẩn** | Sửa bản copy tưởng sửa bản gốc, Boxing ngầm | NullReferenceException, Memory Leak do giữ tham chiếu |

---

## 8. Đúc kết thực tế

Để khai thác tối đa sức mạnh của Struct mà không biến Profiler thành bãi rác ngầm, hãy ghi nhớ các nguyên tắc sống còn sau:

1. **Không thần thánh hóa Struct:** Chỉ dùng Struct cho các đối tượng dữ liệu nhỏ (kích thước lý tưởng `<= 16 bytes`), có vòng đời ngắn, hoặc cần lưu trữ dạng mảng phẳng lớn để tối ưu Cache Locality.
2. **Kỷ luật bất biến với Interface:** Khi cần gọi method interface trên Struct, luôn luôn sử dụng Generic Constraint dạng `where T : struct, IMyInterface`. Tuyệt đối không truyền Struct trực tiếp vào tham số kiểu interface.
3. **Luôn implement `IEquatable<T>`:** Mọi Struct trong dự án nên implement `IEquatable<T>` và nạp chồng toán tử `==`, `!=` để triệt tiêu việc gọi Reflection của `System.ValueType.Equals`.
4. **Luôn gắn `readonly struct` khi struct lớn:** Nếu struct vượt quá 16 bytes và bắt buộc phải truyền qua từ khóa `in`, hãy khai báo `readonly struct` để trình biên dịch không âm thầm sinh ra các bản sao phòng thủ (Defensive Copy).
5. **Đo lường bằng Profiler thật:** Đừng bao giờ suy đoán hiệu năng bằng mắt thường. Hãy dùng Unity Profiler và Deep Profile Memory để xác nhận chính xác cột GC Alloc có thực sự bằng 0 hay không sau mỗi đợt refactor.
