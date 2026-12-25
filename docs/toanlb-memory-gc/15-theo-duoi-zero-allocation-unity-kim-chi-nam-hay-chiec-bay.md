---
title: "Theo đuổi Zero-Alloc trong Unity: Kim chỉ nam tối thượng hay chiếc bẫy cực đoan?"
url: https://toanlb.dev/posts/theo-duoi-zero-allocation-unity-kim-chi-nam-hay-chiec-bay/
date: 2026-10-31
reading_time: "~17 phút đọc"
tags: [memory-garbage-collection]
---

# Theo đuổi Zero-Alloc trong Unity: Kim chỉ nam tối thượng hay chiếc bẫy cực đoan?

> Nguồn: https://toanlb.dev/posts/theo-duoi-zero-allocation-unity-kim-chi-nam-hay-chiec-bay/  
> Ngày đăng: 31 Oct, 2026 • ~17 phút đọc

Hầu như bất kỳ lập trình viên nào khi bắt đầu tìm hiểu sâu về Garbage Collector và hiệu năng trong Unity cũng từng trải qua một giai đoạn tâm lý mang tên: **Cuồng tín Zero-Allocation**.

Cảm giác lần đầu tiên kết nối điện thoại vào máy tính, bật Unity Profiler lên và nhìn thấy cột `GC Alloc` hiển thị con số `0 B` tròn trĩnh mang lại một sự thỏa mãn khó tả. Từ khoảnh khắc đó, một niềm tin tuyệt đối bắt đầu hình thành: code game Unity đẳng cấp là code phải triệt tiêu rác bộ nhớ ở mọi ngóc ngách, bất kể đoạn mã đó nằm ở đâu trong dự án.

Không ít đội ngũ đã biến Zero-Alloc thành một bộ luật bất thành văn mang tính cực đoan: cấm tiệt LINQ trong toàn bộ dự án, cấm dùng lambda closure, cấm tạo chuỗi string hiển thị dù chỉ một lần, và ép mọi tính năng - từ popup cài đặt, hộp thoại xác nhận thoát game, lọc túi đồ, cho đến nạp file JSON - đều phải viết [Object Pool](https://toanlb.dev/posts/instantiate-va-destroy-thuc-su-ton-o-dau-native-cpu-hay-gc/) riêng, cấp phát mảng tĩnh và truyền struct phức tạp qua con trỏ.

Nhưng sau vài tháng áp dụng kỷ luật thép đó, thực tế dự án bắt đầu phản pháo: codebase biến thành một mê cung rối rắm, thời gian phát triển tính năng mới bị đội lên gấp đôi, lỗi rò rỉ trạng thái (state pollution) xuất hiện khắp nơi, và toàn đội đối mặt với nguy cơ cháy deadline nghiêm trọng.

Liệu Zero-Allocation có thực sự là kim chỉ nam tối thượng cho mọi dòng code Unity, hay nó đang trở thành một chiếc bẫy ngụy biện của Premature Optimization? Đâu mới là ranh giới kỹ thuật lành mạnh giữa hiệu năng mượt mà và khả năng bảo trì của dự án?

---

## Ranh giới sống còn: Hot Path và Cold Path

Sai lầm lớn nhất của trường phái cuồng tín Zero-Alloc là xem mọi dòng code trong game đều bình đẳng về mặt hiệu năng. Trong kiến trúc game hiện đại, mã nguồn luôn được phân định rõ ràng thành hai miền thực thi với các ràng buộc kỹ thuật hoàn toàn trái ngược:

```mermaid
flowchart LR
    subgraph HOT["1. Hot Path (Vòng Lặp Nóng)"]
        direction TB
        H1["Update, FixedUpdate, Render Loop"]
        H2["Chạy 60 - 120 lần mỗi giây"]
        H3["BẮT BUỘC: Zero-Alloc Tuyệt Đối"]
        H1 --> H2 --> H3
    end

    subgraph COLD["2. Cold Path (Vòng Lặp Nguội)"]
        direction TB
        C1["Khởi động, Đổi Scene, Mở Popup UI"]
        C2["Chạy 1 lần hoặc vài phút 1 lần"]
        C3["ƯU TIÊN: Code Sạch & Dễ Bảo Trì"]
        C1 --> C2 --> C3
    end

    subgraph OUTCOME["3. Kết Quả Dự Án"]
        direction TB
        O1["FPS ổn định không giật lag"]
        O2["Codebase dễ đọc, kịp deadline"]
        O1 --- O2
    end

    H3 -->|"Giữ vững 60 FPS"| O1
    C3 -->|"Duy trì tiến độ"| O2
```

### 1. Hot Path: Nơi kỷ luật thép là lẽ sống

Hot Path là tập hợp các đoạn mã nằm trực tiếp bên trong vòng lặp game chính: các hàm `Update()`, `FixedUpdate()`, `LateUpdate()`, vòng lặp tính toán vật lý, xử lý va chạm, và các đoạn mã dựng hình Canvas UI chạy đều đặn mỗi frame.

Các đoạn mã này được CPU thực thi từ 60 đến 120 lần mỗi giây. Trên Hot Path, **kỷ luật Zero-Allocation là bắt buộc và không có chỗ cho sự thỏa hiệp**. Chỉ cần mỗi frame chúng ta tiện tay sinh ra một vài chục bytes rác, lượng rác đó khi nhân với hàng trăm entity sẽ tích tụ thành hàng megabyte sau vài giây. Hậu quả trực tiếp là kích hoạt các đợt quét rác định kỳ của [Boehm GC](https://toanlb.dev/posts/tai-sao-gc-da-thu-gom-nhung-ram-khong-giam-heap-fragmentation/), đóng băng [Main Thread](https://toanlb.dev/posts/tai-sao-ads-sdk-bat-buoc-chay-tren-main-thread/) và xé toạc frame budget 16.6ms của mục tiêu 60 FPS.

### 2. Cold Path: Nơi sự trong sáng của code quý hơn vài bytes rác

Cold Path là những vùng mã nguồn có tần suất kích hoạt rất thấp:

- Khởi động game (`Awake`, nạp cấu hình ban đầu).
- Chuyển đổi giữa các Scene hoặc tải dữ liệu phụ bản.
- Người chơi nhấn mở popup Cài đặt, popup Hòm thư, hoặc hộp thoại Xác nhận nhiệm vụ.
- Thao tác sắp xếp túi đồ (Inventory sorting) chỉ diễn ra khi người chơi bấm nút.

Những đoạn mã này thường chỉ chạy đúng một lần, hoặc vài chục phút người chơi mới chạm vào một lần. Ở Cold Path, **việc cố ép Zero-Allocation gần như là một sự lãng phí tài nguyên phát triển vô nghĩa**.

Một hàm mở popup UI có sinh ra 2KB rác C# do dùng chuỗi string hay một câu lệnh LINQ đơn giản cũng hoàn toàn không thể làm drop FPS, bởi vì nó chỉ chạy một lần rồi dừng lại. Lượng rác 2KB đó hoàn toàn nằm gọn trong ngân sách dọn dẹp nhàn rỗi của engine mà không gây bất kỳ tác động tiêu cực nào tới trải nghiệm người chơi.

---

## Nghiên cứu tình huống: Nếu một API sinh 20 bytes GC mỗi frame, có nên sửa ngay không?

Để thấy rõ sự va chạm giữa lý thuyết giáo điều và kỹ thuật thực tế, hãy cùng mổ xẻ một câu hỏi kinh điển mà bất kỳ lập trình viên nào cũng từng tự vấn khi soi Unity Profiler:

> *“Nếu phát hiện một API đang sinh ra đúng 20 bytes GC Alloc mỗi frame trong hàm Update, chúng ta có nên dừng lại để sửa ngay lập tức không?”*

Một câu trả lời mang tính giáo điều thường là: *“Đã ở trong vòng lặp là phải sửa ngay, 1 byte cũng không được chấp nhận!”*. Trong khi đó, một câu trả lời thiếu cẩn trọng lại là: *“Có 20 bytes nhỏ xíu, máy nào chẳng có vài GB RAM, bõ bèn gì mà phải sửa!”*.

Cả hai cách tiếp cận trên đều phiến diện. Một kỹ sư giàu kinh nghiệm sẽ không trả lời vội vã, mà đặt lại **4 câu hỏi định hướng** trước khi quyết định can thiệp:

```mermaid
flowchart LR
    subgraph SCALE["1. Hệ Số Nhân (Scale)"]
        direction TB
        S1["Chạy ở 1 Manager đơn lẻ<br/>= 1.2 KB/giây (Rất an toàn)"]
        S2["Chạy ở 500 Quái vật<br/>= 600 KB/giây (Thảm họa)"]
    end

    subgraph COST["2. Chi Phí Sửa (Cost)"]
        direction TB
        C1["Đổi CompareTag, cache delegate<br/>= Sửa ngay trong 2 phút"]
        C2["Đập đi xây lại kiến trúc Pool<br/>= Ghi nhận, đo trên máy thật"]
    end

    subgraph DECISION["3. Quyết Định Kỹ Thuật"]
        direction TB
        D1["Ưu tiên sửa Hot Path có hệ số nhân cao"]
        D2["Tránh Premature Optimization ở vùng cô lập"]
    end

    SCALE --> DECISION
    COST --> DECISION
```

### 1. Hệ số nhân của API đó là bao nhiêu?

- **Nếu API chỉ chạy trên một GameObject duy nhất** (ví dụ `GameTimer` cập nhật đồng hồ đếm ngược): Ở 60 FPS, 20 bytes mỗi frame tương đương 1.2KB mỗi giây. Người chơi phải chơi liên tục hơn 14 phút mới tích lũy được 1MB rác. Con số này hoàn toàn nằm trong tầm kiểm soát của [Incremental GC](https://toanlb.dev/posts/incremental-gc-unity-co-that-su-giai-quyet-triet-de-giat-lag/).
- **Nếu API nằm trong logic của quái vật hoặc đạn**, và màn chơi có 500 quái vật cùng hoạt động: 20 bytes×500 entities×60 FPS=600.000 bytes/giaˆy≈600 KB/giaˆy!20 \text{ bytes} \times 500 \text{ entities} \times 60 \text{ FPS} = 600.000 \text{ bytes/giây} \approx 600\text{ KB/giây!}20 bytes×500 entities×60 FPS=600.000 bytes/giaˆy≈600 KB/giaˆy! Chỉ sau đúng một phút giao tranh, hệ thống đã xả ra gần 36MB rác trên Managed Heap. Đây chính là hiện tượng “cái chết vì ngàn vết cắt nhỏ” (death by a thousand cuts), kết hợp với cơ chế non-compacting của Boehm GC sẽ băm nát bộ nhớ thành các lỗ hổng li ti, ép Managed Heap phải phình to liên tục. Trường hợp này bắt buộc phải sửa ngay lập tức!

### 2. Chi phí sửa chữa và rủi ro sinh bug là bao nhiêu?

- Nếu việc sửa chữa chỉ tốn 1 đến 2 phút và hoàn toàn an toàn (ví dụ: thay `gameObject.tag == "Player"` bằng `CompareTag("Player")`, thay phép cộng chuỗi bằng `TMP_Text.SetText`, hoặc cache delegate event): Hãy sửa ngay lập tức để giữ cho Profiler luôn sạch sẽ và hình thành thói quen viết code cẩn thận.
- Nếu để sửa 20 bytes đó mà phải đập bỏ một cấu trúc code đang chạy ổn định, thay thế bằng một hệ thống Object Pool phức tạp kéo dài hàng trăm dòng, làm code trở nên khó đọc và tiềm ẩn rủi ro sinh bug logic: Hãy dừng lại! Ghi nhận điểm nghẽn đó vào danh sách kỹ thuật cần theo dõi và chỉ tối ưu khi phép đo Profiler trên thiết bị thật chứng minh nó là nút thắt cổ chai.

---

## Ba cái giá đắt đỏ khi cuồng tín Zero-Allocation

Khi một đội ngũ bị cuốn vào cơn lốc Zero-Alloc cực đoan và áp đặt nó lên cả Cold Path, dự án sẽ phải trả ba cái giá vô cùng đắt đỏ:

### 1. Codebase rối rắm và suy giảm nghiêm trọng khả năng đọc hiểu

Hãy so sánh hai cách viết cho một tính năng ở Cold Path: Lọc ra 3 món trang bị có sức mạnh cao nhất trong hòm đồ của người chơi khi mở túi đồ:

```csharp
public enum InventoryItemType { Weapon, Armor, Consumable }

public class InventoryEntry
{
    public InventoryItemType Type { get; set; }
    public int Power { get; set; }
}

public class InventoryFilterExample
{
    public List<InventoryEntry> GetTopWeapons(List<InventoryEntry> inventoryItems)
    {
        // Cách viết tự nhiên, trong sáng bằng LINQ (Chỉ tốn vài chục bytes rác khi bấm mở túi)
        return inventoryItems
            .Where(item => item.Type == InventoryItemType.Weapon)
            .OrderByDescending(item => item.Power)
            .Take(3)
            .ToList();
    }
}
```

Đoạn code trên mất đúng 5 dòng, bất kỳ lập trình viên nào nhìn vào cũng hiểu ngay nghiệp vụ trong 3 giây.

Nhưng nếu bị ám ảnh bởi Zero-Alloc, lập trình viên sẽ bị ép viết thành 40 dòng: tạo mảng tĩnh tái sử dụng, viết thuật toán sắp xếp nổi bọt (bubble sort) thủ công để né delegate so sánh của `OrderBy`, bẫy index, và dọn sạch buffer sau khi đọc. Khi một game designer muốn bổ sung thêm điều kiện *“chỉ lấy vũ khí có độ bền > 50%”*, đoạn code 40 dòng thủ công kia sẽ trở thành một quả bom nổ chậm dễ phát sinh lỗi out-of-range và tốn gấp 10 lần thời gian để sửa đổi.

### 2. Chi phí cơ hội bị đốt cháy và trễ hạn phát hành

Thời gian và sự tập trung của đội ngũ lập trình viên là tài nguyên quý giá nhất trong sản xuất game.

Nếu chúng ta dành ra 3 ngày làm việc chỉ để viết một hệ thống Object Pool phức tạp cho popup Xác nhận thoát game nhằm triệt tiêu 100 bytes rác của hộp thoại, chúng ta đã đánh mất 3 ngày đó cho việc:

- Chăm chút cảm giác đánh đấm và độ nảy của đòn đánh (Game Feel).
- Tinh chỉnh shader và ánh sáng để game chạy mượt hơn trên máy yếu.
- Tìm và diệt các lỗi logic nghiêm trọng trong hệ thống nhiệm vụ.

Một tựa game có thể đạt 0 bytes GC Alloc ở mọi màn hình nhưng gameplay tẻ nhạt, thiếu tính năng và trễ hạn ra mắt thì sản phẩm đó vẫn là một thất bại thương mại.

### 3. Cái bẫy phình bộ nhớ tĩnh và ô nhiễm trạng thái

Tâm lý “cái gì cũng đem đi Pool” dẫn tới một nghịch lý trớ trêu: để né vài kilobyte rác trên Managed Heap, chúng ta lại neo giữ hàng chục megabyte bộ nhớ tĩnh trong RAM thông qua các danh sách Pool dự phòng.

Nguy hiểm hơn, việc tái sử dụng object từ Pool đòi hỏi kỷ luật reset trạng thái (State Reset) hoàn hảo 100%. Chỉ cần người viết quên gán lại một biến cờ boolean, quên hủy đăng ký một event listener, hoặc quên reset lại thanh máu, object khi được lấy ra từ Pool ở lần tiếp theo sẽ mang theo trạng thái rác của lần dùng trước, sinh ra những con bọ logic chập chờn (intermittent bugs) cực kỳ khó tái hiện và truy vết.

---

## Cạm bẫy thực sự ở Cold Path: Peak Memory chứ không phải FPS

Nhiều anh em thường nghĩ: *“Nếu Cold Path không sợ giật lag, vậy thì tôi cứ tha hồ new object thoải mái lúc nạp màn chơi?”*.

Đây lại là một cái bẫy kỹ thuật khác ở chiều ngược lại!

Trên Cold Path, rác không làm tụt FPS vì lúc đó game đang ở màn hình chờ (Loading Screen) hoặc người chơi đang dừng tay đọc chữ. Tuy nhiên, rác khối lượng lớn ở Cold Path sẽ kích hoạt cơ chế nguy hiểm nhất của Boehm GC: **Đẩy vọt đỉnh bộ nhớ (Peak Memory) lên mức High-Water Mark mới.**

Hãy hình dung khi chuyển Scene, chúng ta nạp một tệp cấu hình JSON nặng 10MB. Nếu code phân tích dữ liệu một cách cẩu thả, tạo ra hàng ngàn chuỗi string tạm thời và các class trung gian ngốn 80MB rác C#:

- Managed Heap lập tức bị ép phình từ 40MB lên 120MB để chứa khối dữ liệu tạm này.
- Khi việc nạp hoàn tất, 80MB rác đó chết đi. Nhưng vì Boehm GC trong Unity là **non-compacting**, đỉnh 120MB đó sẽ **giữ nguyên vĩnh viễn và không bao giờ co lại** trong suốt phần đời còn lại của ứng dụng!
- Mức RAM nền của game đã bị đẩy lên cao một cách vô ích, thu hẹp khoảng cách an toàn tới hạn mức của Jetsam (iOS) hay LowMemoryKiller (Android), khiến game dễ bị hệ điều hành tiêu diệt khi bước vào các trận chiến nặng tiếp theo.

**Nguyên tắc vàng:** Ở Cold Path, chúng ta không cần quan tâm tới các vụn rác vài kilobyte, nhưng bắt buộc phải cảnh giác cao độ trước các đợt cấp phát đột biến hàng chục megabyte (Spike Allocations) có nguy cơ đẩy đỉnh High-Water Mark lên trần!

---

## Code C# minh họa: Phân định ranh giới Hot Path vs Cold Path

Để minh họa cho tư duy tối ưu thực dụng, hãy xem xét bài toán trong một tựa game **Action RPG Swarm**.

Chúng ta có hai hệ thống hoàn toàn tách biệt:

1. **Hệ thống Hot Path (`SpatialCombatEvaluator`):** Tính toán va chạm và sát thương cho hàng trăm quái vật mỗi frame. Ở đây, chúng ta áp dụng kỷ luật Zero-Alloc thép với bộ đệm cố định và `ReadOnlySpan<T>`.
2. **Hệ thống Cold Path (`InventoryRewardProcessor`):** Lọc và sắp xếp phần thưởng nhiệm vụ khi người chơi mở hòm đồ sau trận đấu. Ở đây, chúng ta ưu tiên code trong sáng, dễ đọc và dễ mở rộng.

```csharp
using System;
using System.Collections.Generic;

// =========================================================================
// 1. HOT PATH: KỶ LUẬT ZERO-ALLOC TUYỆT ĐỐI CHO VÒNG LẶP GAMEPLAY
// =========================================================================

public readonly struct CombatTarget
{
    public int EntityId { get; }
    public float Distance { get; }
    public int Armor { get; }

    public CombatTarget(int entityId, float distance, int armor)
    {
        EntityId = entityId;
        Distance = distance;
        Armor = armor;
    }
}

public readonly struct EvaluatedDamageResult
{
    public int EntityId { get; }
    public int FinalDamage { get; }

    public EvaluatedDamageResult(int entityId, int finalDamage)
    {
        EntityId = entityId;
        FinalDamage = finalDamage;
    }
}

// Bộ xử lý tính toán sát thương diện rộng: 0 bytes GC Alloc mỗi frame
public class SpatialCombatEvaluator
{
    private readonly EvaluatedDamageResult[] _resultBuffer;
    private readonly int _maxCapacity;
    private int _evaluatedCount;

    public int EvaluatedCount => _evaluatedCount;

    public SpatialCombatEvaluator(int maxCapacity)
    {
        _maxCapacity = maxCapacity > 0 ? maxCapacity : throw new ArgumentOutOfRangeException(nameof(maxCapacity));
        _resultBuffer = new EvaluatedDamageResult[_maxCapacity];
    }

    // Hot Path chạy 60 lần/giây: Thao tác trên Span và buffer cố định, tuyệt đối không new object
    public int EvaluateCombatHits(ReadOnlySpan<CombatTarget> targets, float aoeRadius, int rawPower)
    {
        int count = 0;
        for (int i = 0; i < targets.Length && count < _maxCapacity; i++)
        {
            var target = targets[i];
            if (target.Distance <= aoeRadius)
            {
                int effectiveDamage = Math.Max(1, rawPower - target.Armor);
                _resultBuffer[count] = new EvaluatedDamageResult(target.EntityId, effectiveDamage);
                count++;
            }
        }

        _evaluatedCount = count;
        return count;
    }

    public EvaluatedDamageResult GetResult(int index)
    {
        if (index < 0 || index >= _evaluatedCount)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }
        return _resultBuffer[index];
    }
}

// =========================================================================
// 2. COLD PATH: ƯU TIÊN SỰ TRONG SÁNG, DỄ BẢO TRÌ VÀ MỞ RỘNG
// =========================================================================

public enum RewardTier
{
    Common,
    Rare,
    Epic,
    Legendary
}

public class QuestRewardItem
{
    public string ItemId { get; }
    public RewardTier Tier { get; }
    public int ItemScore { get; }

    public QuestRewardItem(string itemId, RewardTier tier, int itemScore)
    {
        ItemId = itemId;
        Tier = tier;
        ItemScore = itemScore;
    }
}

// Xử lý lọc phần thưởng khi hoàn thành nhiệm vụ (Chạy 1 lần khi mở hòm)
public class InventoryRewardProcessor
{
    // Cold Path: Viết code trong sáng, dễ đọc bằng List và vòng lặp tự nhiên
    public List<QuestRewardItem> FilterTopRewards(IEnumerable<QuestRewardItem> availableRewards, RewardTier minimumTier, int limit)
    {
        if (availableRewards == null) throw new ArgumentNullException(nameof(availableRewards));
        if (limit <= 0) return new List<QuestRewardItem>();

        var qualifiedItems = new List<QuestRewardItem>();

        foreach (var item in availableRewards)
        {
            if (item != null && item.Tier >= minimumTier)
            {
                qualifiedItems.Add(item);
            }
        }

        // Sắp xếp theo điểm sức mạnh giảm dần
        qualifiedItems.Sort((a, b) => b.ItemScore.CompareTo(a.ItemScore));

        // Cắt lấy số lượng giới hạn theo yêu cầu
        if (qualifiedItems.Count > limit)
        {
            return qualifiedItems.GetRange(0, limit);
        }

        return qualifiedItems;
    }
}
```

### Bộ kiểm thử tự động với NUnit

Để chứng minh cả hai hệ thống hoạt động chính xác theo đúng chức năng thiết kế và bảo vệ tính toàn vẹn của logic, chúng ta xây dựng khối Unit Test toàn diện:

```csharp
using System;
using System.Collections.Generic;
using NUnit.Framework;

[TestFixture]
public class AllocationStrategyTests
{
    [Test]
    public void HotPath_EvaluateCombatHits_ComputesAccuratelyWithoutBufferOverflow()
    {
        // Kiểm thử Hot Path: Duyệt 4 mục tiêu với bán kính AoE = 5.0
        var evaluator = new SpatialCombatEvaluator(maxCapacity: 10);
        var targets = new CombatTarget[]
        {
            new(101, distance: 2.5f, armor: 10),
            new(102, distance: 4.8f, armor: 30),
            new(103, distance: 6.2f, armor: 5), // Nằm ngoài bán kính
            new(104, distance: 1.0f, armor: 50)
        };

        int hits = evaluator.EvaluateCombatHits(targets, aoeRadius: 5.0f, rawPower: 45);

        Assert.AreEqual(3, hits);
        Assert.AreEqual(3, evaluator.EvaluatedCount);

        // Mục tiêu 1: 45 - 10 = 35 sát thương
        var hit1 = evaluator.GetResult(0);
        Assert.AreEqual(101, hit1.EntityId);
        Assert.AreEqual(35, hit1.FinalDamage);

        // Mục tiêu 2: 45 - 30 = 15 sát thương
        var hit2 = evaluator.GetResult(1);
        Assert.AreEqual(102, hit2.EntityId);
        Assert.AreEqual(15, hit2.FinalDamage);

        // Mục tiêu 4: 45 - 50 = sát thương tối thiểu là 1
        var hit3 = evaluator.GetResult(2);
        Assert.AreEqual(104, hit3.EntityId);
        Assert.AreEqual(1, hit3.FinalDamage);
    }

    [Test]
    public void HotPath_GetResult_OutOfBounds_ThrowsArgumentOutOfRangeException()
    {
        var evaluator = new SpatialCombatEvaluator(maxCapacity: 5);
        var targets = new CombatTarget[] { new(1, 1.0f, 0) };
        evaluator.EvaluateCombatHits(targets, 2.0f, 10);

        Assert.Throws<ArgumentOutOfRangeException>(() => evaluator.GetResult(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => evaluator.GetResult(1));
    }

    [Test]
    public void ColdPath_FilterTopRewards_SortsAndLimitsCorrectly()
    {
        // Kiểm thử Cold Path: Lọc danh sách quà với minimumTier = Rare, limit = 2
        var processor = new InventoryRewardProcessor();
        var rawRewards = new List<QuestRewardItem>
        {
            new("Item_Common_Sword", RewardTier.Common, 10),
            new("Item_Rare_Bow", RewardTier.Rare, 50),
            new("Item_Legendary_Staff", RewardTier.Legendary, 120),
            new("Item_Epic_Dagger", RewardTier.Epic, 85)
        };

        var filtered = processor.FilterTopRewards(rawRewards, RewardTier.Rare, limit: 2);

        Assert.AreEqual(2, filtered.Count);
        // Món đầu tiên phải là Legendary (điểm 120)
        Assert.AreEqual("Item_Legendary_Staff", filtered[0].ItemId);
        Assert.AreEqual(120, filtered[0].ItemScore);
        // Món thứ hai phải là Epic (điểm 85)
        Assert.AreEqual("Item_Epic_Dagger", filtered[1].ItemId);
        Assert.AreEqual(85, filtered[1].ItemScore);
    }

    [Test]
    public void ColdPath_FilterTopRewards_NullOrEmptyInput_HandlesSafely()
    {
        var processor = new InventoryRewardProcessor();

        Assert.Throws<ArgumentNullException>(() => processor.FilterTopRewards(null, RewardTier.Common, 5));

        var emptyList = new List<QuestRewardItem>();
        var result = processor.FilterTopRewards(emptyList, RewardTier.Common, 5);
        Assert.AreEqual(0, result.Count);
    }
}
```

---

## Bảng so sánh Trade-off: Cuồng tín Zero-Alloc vs Tối ưu thực dụng

Mọi quyết định kỹ thuật đều là sự thỏa hiệp có tính toán. Bảng dưới đây so sánh hai trường phái tiếp cận trong một dự án game Unity:

| Tiêu chí đánh giá | Trường phái Cuồng tín Zero-Alloc | Trường phái Kỷ luật Thực dụng (Pragmatic) |
| --- | --- | --- |
| **Chiến lược trên Hot Path** | Triệt tiêu 100% rác bộ nhớ | Triệt tiêu 100% rác bộ nhớ bằng buffer tái sử dụng |
| **Chiến lược trên Cold Path** | Ép dùng Pool, mảng tĩnh, cấm LINQ | Ưu tiên code trong sáng, dễ đọc, dễ mở rộng |
| **Độ phức tạp codebase** | Rất cao, khó đọc, người mới mất nhiều thời gian hòa nhập | Cân bằng, cấu trúc rõ ràng, dễ bảo trì lâu dài |
| **Tốc độ phát triển (Velocity)** | Chậm chạp, tốn thời gian cho việc tối ưu vụn vặt | Nhanh, tập trung tối đa thời gian cho trải nghiệm gameplay |
| **Rủi ro bug tiềm ẩn** | Dễ rò rỉ trạng thái (Pool state pollution), bug index | Thấp, giảm thiểu tối đa các cấu trúc dữ liệu tự chế |
| **Kiểm soát đỉnh RAM** | Dễ phình RAM tĩnh do ôm quá nhiều pool dự phòng | Kiểm soát tốt đỉnh RAM bằng việc dọn asset có vòng đời |

---

## Đúc kết kinh nghiệm

- **Zero-Allocation là kỷ luật sống còn cho Hot Path**, nhưng sẽ biến thành chiếc bẫy Premature Optimization nếu bị áp đặt một cách mù quáng lên Cold Path.
- **Trước khi sửa một dòng code sinh 20 bytes GC Alloc**, hãy luôn tự hỏi về hệ số nhân (Scale) và chi phí sửa chữa. Sửa nhanh thì làm ngay để tránh nợ kỹ thuật, nhưng đừng đập đi xây lại kiến trúc nếu đoạn code đó chỉ chạy cô lập ở một nơi duy nhất.
- **Ở Cold Path, kẻ thù thực sự là Peak Memory chứ không phải FPS**. Đừng bận tâm về vài kilobyte rác của chuỗi string hay LINQ, nhưng hãy kiểm soát chặt chẽ các đợt cấp phát dữ liệu đột biến hàng chục megabyte lúc nạp màn chơi để không đẩy High-Water Mark của Managed Heap lên trần.
- Một kỹ sư giỏi không phải là người viết ra những đoạn mã phức tạp nhất để né tránh từng byte rác một cách cực đoan, mà là người biết **tối ưu đúng lúc, đúng chỗ** để vừa đảm bảo 60 FPS mượt mà cho người chơi, vừa giữ cho tiến độ dự án luôn về đích đúng hẹn.
