---
title: "Mỗi frame allocate 1 KB, 60 FPS tích lũy 3.6 MB mỗi phút: String trong game đang ngốn bao nhiêu rác GC?"
url: https://toanlb.dev/posts/moi-frame-allocate-1kb-60fps-string-gc-alloc/
date: 2026-10-26
reading_time: "~17 phút đọc"
tags: [memory-garbage-collection, ui-performance]
---

# Mỗi frame allocate 1 KB, 60 FPS tích lũy 3.6 MB mỗi phút: String trong game đang ngốn bao nhiêu rác GC?

> Nguồn: https://toanlb.dev/posts/moi-frame-allocate-1kb-60fps-string-gc-alloc/  
> Ngày đăng: 26 Oct, 2026 • ~17 phút đọc

Khi mở Unity Profiler lên để soi hiệu năng game trên thiết bị di động, nếu thấy cột `GC.Alloc` trong hàm `Update` báo một con số khiêm tốn cỡ 800 bytes đến 1 KB mỗi frame, phản xạ thường gặp của nhiều anh em là tặc lưỡi bỏ qua: *“Có 1 KB bõ bèn gì, game chạy mượt 60 FPS là được!”*.

Thế nhưng, toán học trong game engine không bao giờ nói dối. Hãy làm một phép nhân đơn giản:

- 60 FPS nghĩa là 60 lần thực thi mỗi giây.
- 1 KB mỗi frame tương đương **60 KB rác mỗi giây**.
- Chỉ sau một phút chơi game, [Managed Heap](https://toanlb.dev/posts/tai-sao-gc-da-thu-gom-nhung-ram-khong-giam-heap-fragmentation/) đã phải gánh **3.6 MB rác**.
- Sau một giờ cày cuốc, con số tích lũy lên tới hơn **216 MB bộ nhớ rác** cần Garbage Collector dọn dẹp.

Trên các thiết bị di động tầm trung, khi lượng rác tích lũy vượt ngưỡng bộ đệm, Garbage Collector bắt buộc phải kích hoạt một chu kỳ thu gom toàn diện. Dù Unity hiện tại đã hỗ trợ [Incremental GC](https://toanlb.dev/posts/incremental-gc-unity-co-that-su-giai-quyet-triet-de-giat-lag/) để chia nhỏ thời gian quét qua từng frame, nhưng tần suất dồn dập của hàng trăm nghìn object rác vứt bỏ liên tục sẽ khiến CPU bị chiếm dụng chu kỳ xử lý, dẫn tới hiện tượng giật cục nhẹ (micro-stutter) và tụt khung hình đột ngột đúng vào lúc giao tranh căng thẳng.

Và khi đào sâu vào Call Stacks của Profiler, thủ phạm lớn nhất, âm thầm nhất trong hàm `Update` hay các Coroutine thường không nằm ở thuật toán vật lý phức tạp, mà lại xuất phát từ những dòng code gán chữ hiển thị lên giao diện người dùng: **Thao tác xử lý chuỗi String trên UI Text**.

---

## Bản chất bên dưới: Vì sao String là kẻ âm thầm tích lũy rác trong C#?

Để hiểu tại sao một dòng gán chữ đơn giản lại có thể xả hàng megabyte rác vào bộ nhớ, chúng ta cần nhìn thẳng vào bản chất thiết kế của kiểu dữ liệu `System.String` trong môi trường runtime .NET CLR và IL2CPP.

### Tính chất bất biến (Immutable) của Reference Type

Trong C#, `string` là một kiểu tham chiếu (Reference Type), nhưng lại được thiết kế với đặc tính bất biến (Immutable). Điều này có nghĩa là một khi một đối tượng chuỗi đã được tạo ra trên Managed Heap, nội dung mảng ký tự bên trong vùng nhớ của nó sẽ vĩnh viễn không bao giờ có thể sửa đổi.

Bất kỳ thao tác nào tưởng như đang biến đổi chuỗi (nối chuỗi, cắt chuỗi, viết hoa, thay thế ký tự) thực chất đều là quá trình runtime cấp phát một vùng nhớ hoàn toàn mới trên Heap, sao chép dữ liệu sang, và vứt bỏ đối tượng chuỗi cũ cho Garbage Collector thu dọn.

Hãy quan sát một đoạn code cập nhật thanh máu rất quen thuộc trong các dự án Action RPG:

```csharp
public class HealthBarBadExample : MonoBehaviour
{
    private int _currentHp = 850;
    private int _maxHp = 1000;
    public string LastResult { get; private set; }

    void Update()
    {
        // Mỗi frame đều cấp phát các string object mới trên Managed Heap
        LastResult = "HP: " + _currentHp + " / " + _maxHp;
    }
}
```

Dưới nắp ca-pô, trình biên dịch C# sẽ dịch toán tử `+` trên thành phương thức `string.Concat(object, object, object, object)`. Chuỗi sự kiện diễn ra trên Managed Heap trong đúng một frame duy nhất gồm có:

1. **Boxing số nguyên:** `_currentHp` và `_maxHp` là kiểu tham trị `int` (Value Type). Để truyền vào hàm nhận `object`, runtime buộc phải bọc (Box) từng số vào một ô nhớ mới trên Heap (mất 24 bytes cho mỗi biến trên kiến trúc 64-bit).
2. **Cấp phát chuỗi trung gian:** Lời gọi chuyển đổi giá trị số thành chuỗi sinh thêm các đối tượng chuỗi tạm thời trên Heap.
3. **Cấp phát chuỗi kết quả:** Phương thức nối chuỗi cấp phát thêm một vùng nhớ Heap mới toanh để chứa chuỗi hoàn chỉnh `"HP: 850 / 1000"`.
4. **Vứt bỏ rác:** Ngay ở frame kế tiếp, toàn bộ các đối tượng chuỗi tạm thời và chuỗi kết quả của frame trước trở thành rác không còn ai trỏ tới, nằm chờ GC quét qua.

Nếu game của chúng ta có đồng thời thanh máu nhân vật, thanh mana, thanh lá chắn của boss, bộ đếm combo, đồng hồ đếm ngược và thanh đo tốc độ cùng chạy trong `Update`, tổng lượng rác sinh ra chỉ riêng cho việc hiển thị UI sẽ chạm mốc 5 đến 10 KB mỗi frame một cách dễ dàng.

---

## Cú lừa mang tên StringBuilder: Vì sao ToString vẫn sinh rác?

Khi nhận ra sự nguy hiểm của việc cộng chuỗi `+` hoặc String Interpolation `$""`, phản xạ kỹ thuật tiếp theo của hầu hết anh em là chuyển sang dùng `StringBuilder`. Lý thuyết trong sách vở luôn dặn rằng: *StringBuilder sử dụng bộ đệm ký tự nội bộ có thể tái sử dụng, giúp triệt tiêu việc cấp phát chuỗi mới*.

Nhưng khi đưa vào dự án thực tế, rất nhiều anh em vẫn ngã ngửa khi thấy Profiler tiếp tục báo đỏ cột `GC.Alloc`. Nguyên nhân nằm ở hai cạm bẫy sau:

### Cạm bẫy 1: Khởi tạo StringBuilder cục bộ bên trong vòng lặp

Cách viết vội vàng phổ biến nhất là:

```csharp
public class NaiveStringBuilderUpdate : MonoBehaviour
{
    private int _score = 100;
    public string LastResult { get; private set; }

    void Update()
    {
        // Cạm bẫy: Cấp phát mới StringBuilder liên tục mỗi frame
        var sb = new System.Text.StringBuilder();
        sb.Append("Score: ").Append(_score);
        LastResult = sb.ToString();
    }
}
```

Cách làm này thậm chí còn gây tốn kém bộ nhớ hơn cả việc cộng chuỗi ban đầu. Mỗi lần `new StringBuilder()`, runtime không chỉ cấp phát đối tượng `StringBuilder` trên Heap, mà còn cấp phát thêm một mảng ký tự nội bộ `char[]` làm bộ đệm. Cứ mỗi frame trôi qua, một cặp đối tượng này lại bị vứt vào đống rác của GC.

### Cạm bẫy 2: Nút thắt oan nghiệt tại điểm gọi ToString()

Rút kinh nghiệm, chúng ta chuyển sang tái sử dụng một đối tượng `StringBuilder` duy nhất bằng cách tạo static hoặc private field:

```csharp
public class CachedStringBuilderUpdate : MonoBehaviour
{
    private static readonly System.Text.StringBuilder s_Builder = new(64);
    private int _score = 100;
    public string LastResult { get; private set; }

    void Update()
    {
        s_Builder.Clear();
        s_Builder.Append("Score: ").Append(_score);

        // Điểm nghẽn: Hàm ToString() vẫn cấp phát một chuỗi string mới trên Heap!
        LastResult = s_Builder.ToString();
    }
}
```

Đây chính là nút thắt cốt lõi: Property `Text.text` của Unity uGUI cũng như `TMP_Text.text` của TextMeshPro có chữ ký bắt buộc nhận vào một đối tượng kiểu `string`.

Khi gọi `s_Builder.ToString()`, `StringBuilder` buộc phải tạo ra một đối tượng `System.String` hoàn toàn mới trên Managed Heap để trả về cho property `.text`.

`StringBuilder` chỉ giúp chúng ta giải quyết được bài toán **loại bỏ các chuỗi rác trung gian** khi ghép nối nhiều biến số phức tạp lại với nhau. Nhưng ở khâu gán đầu ra cuối cùng lên màn hình, **GC Alloc vẫn diễn ra 100% ở mỗi frame**.

---

## 3 Cấp độ Giải pháp Zero-Alloc cho UI Text trong thực tế

Để thực sự triệt tiêu hoàn toàn lượng rác này, chúng ta cần áp dụng các giải pháp kiến trúc phân tầng tùy theo tính chất của từng loại dữ liệu UI.

```mermaid
flowchart TD
    subgraph S1["1. Luồng truyền thống: Sinh rác liên tục mỗi frame"]
        direction LR
        A1["Nối chuỗi / StringBuilder.ToString()"] -->|"Cấp phát Heap"| B1["Heap Alloc: 40-120 B / frame"]
        B1 -->|"Tích lũy 3.6 MB / phút"| C1["GC Spikes & Drop Frame"]
    end

    subgraph S2["2. Kiến trúc Zero-Alloc UI: 3 Cấp độ tối ưu"]
        direction TB
        A2["Dải số nguyên hẹp: 0-999"] -->|"Lookup Table"| B2["Tái sử dụng Static Ref: 0 Bytes"]
        A3["Chỉ số biến thiên: Máu, Điểm"] -->|"TMP SetText"| B3["Ghi trực tiếp char buffer: 0 Bytes"]
        A4["Chuỗi động phức tạp: Combat Log"] -->|"Struct Buffer"| B4["SetCharArray vào TMP: 0 Bytes"]
    end

    S1 -.->|"Refactor tối ưu hóa"| S2
```

### Cấp độ 1: Lookup Table (Bảng chuỗi khởi tạo sẵn cho số nguyên có biên độ)

Trong game, rất nhiều chỉ số UI thực chất chỉ dao động trong một khoảng số nguyên xác định:

- Điểm máu phần trăm: từ `0` đến `100`.
- Đồng hồ đếm ngược từng giây: từ `0` đến `59`.
- Số lượng đạn trong băng: từ `0` đến `99`.
- Chỉ số FPS hiển thị: từ `0` đến `240`.

Với dải giá trị này, giải pháp nhanh gọn và đạt [Zero-Alloc](https://toanlb.dev/posts/theo-duoi-zero-allocation-unity-kim-chi-nam-hay-chiec-bay/) tuyệt đối là tạo sẵn một bảng tra cứu chuỗi (Lookup Table) tĩnh một lần duy nhất lúc khởi động game. Khi cập nhật UI, chúng ta chỉ việc trỏ thẳng vào đối tượng chuỗi đã có sẵn trong static memory:

```csharp
public static class NumericLookupCache
{
    private static readonly string[] s_Numbers = new string[1000];

    static NumericLookupCache()
    {
        for (int i = 0; i < s_Numbers.Length; i++)
        {
            s_Numbers[i] = i.ToString();
        }
    }

    public static string GetString(int value)
    {
        if ((uint)value < (uint)s_Numbers.Length)
        {
            return s_Numbers[value];
        }
        return value.ToString(); // Fallback an toàn nếu vượt biên
    }
}
```

- **Ưu điểm:** Cực kỳ đơn giản, tương thích với cả uGUI `Text` truyền thống lẫn `TextMeshPro`, tốc độ truy xuất mảng tức thì (O(1)O(1)O(1)).
- **Đánh đổi:** Tốn một lượng RAM tĩnh nhỏ (mảng 1.000 phần tử tốn khoảng vài chục KB bộ nhớ), không thể áp dụng cho số thực có phần thập phân hoặc chuỗi ghép câu động.

### Cấp độ 2: Tận dụng các overload chuyên biệt của TextMeshPro SetText

Hầu hết các dự án Unity hiện đại đều đã chuyển sang dùng TextMeshPro (TMP). Tuy nhiên, nhiều anh em vẫn giữ thói quen cũ là gán qua property `.text`.

TextMeshPro cung cấp một tập hợp các overload của hàm `SetText` được tối ưu hóa cực sâu:

```csharp
public interface ITextMeshProAdapter
{
    // Overload nhận trực tiếp int mà không gây Boxing hay sinh String mới
    void SetText(string format, int arg0, int arg1);

    // Overload nhận float với số chữ số phần thập phân quy định
    void SetText(string format, float arg0);

    // Đẩy trực tiếp mảng char[] vào TMP, không thông qua String trung gian
    void SetCharArray(char[] sourceText, int start, int length);
}
```

#### Cơ chế hoạt động bên dưới của SetText

Khi gọi `tmpText.SetText("Score: {0}", score)`, TextMeshPro không dùng `string.Format`. Thay vào đó, hàm sẽ:

1. Duyệt qua chuỗi định dạng mẫu.
2. Khi gặp vị trí placeholder `{0}`, TMP đọc trực tiếp giá trị số nguyên nhị phân và phân tích từng chữ số từ hàng đơn vị, hàng chục, hàng trăm.
3. Ghi trực tiếp các mã ký tự ASCII/Unicode vào mảng ký tự nội bộ `m_char_Array` của chính component TextMeshPro.
4. Bỏ qua hoàn toàn việc khởi tạo đối tượng `System.String` trên Managed Heap.

#### Hai lưu ý kỹ thuật quan trọng khi sử dụng SetText

Thứ nhất, overload `SetText(string, float)` của TextMeshPro đang cố định dấu phân cách phần thập phân là dấu chấm `.`. Nó không tự động thích ứng theo `CultureInfo` địa phương hóa (như một số quốc gia châu Âu dùng dấu phẩy `,`). Nếu dự án bắt buộc phải địa phương hóa hiển thị số thập phân, overload này sẽ không đáp ứng được.

Thứ hai, **đây là cái bẫy đánh đổi CPU rất lớn**: Khi gán qua property `.text = newStr`, mã nguồn của TMP có một bước kiểm tra:

```csharp
public class TextMeshProDirtyCheckDemo
{
    private string _currentText = "";

    public void UpdateTextProperty(string value)
    {
        // Property text có kiểm tra chuỗi cũ để tránh rebuild mesh thừa
        if (_currentText == value) return;
        _currentText = value;
    }
}
```

Nếu nội dung không thay đổi, TMP sẽ bỏ qua và không làm gì cả. Ngược lại, hàm `SetText` **luôn luôn đánh dấu dirty và ép TextMeshPro phải tính toán lại mesh hình học (regenerate mesh) ở cuối frame**, bất kể giá trị số truyền vào có thay đổi hay không!

Do đó, một nguyên tắc sống còn khi dùng `SetText` là: **Chỉ gọi hàm khi giá trị thực sự có sự thay đổi (Dirty check)**.

### Cấp độ 3: Struct Buffer và bộ định dạng Zero-Alloc cho tần suất cao

Với những hệ thống có tần suất cập nhật chuỗi dồn dập như Combat Log, khung chat toàn server, chuỗi sát thương nhảy liên tục (Floating Damage Text), hoặc cụm đồng hồ đo tốc độ xe hơi mô phỏng (Automotive HMI Cluster), chúng ta cần một cơ chế dựng chuỗi phức tạp nhưng vẫn đảm bảo 0 bytes GC Alloc.

Các giải pháp chuyên sâu trong ngành như `ZString` hoặc `ValueStringBuilder` sử dụng một kỹ thuật kiến trúc rất đẹp:

1. **Builder là Struct (Value Type):** Thay vì là một class nằm trên Heap, bản thân bộ dựng chuỗi là một `ref struct` chỉ tồn tại trên Stack trong phạm vi hàm gọi.
2. **Buffer mượn từ Pool:** Mảng ký tự đệm không được `new` tự do, mà được mượn tạm từ `ArrayPool<char>.Shared` hoặc vùng nhớ `stackalloc` trên Stack.
3. **Phương thức Generic:** Mọi hàm `Append<T>(T value)` đều dùng generic constraint để tránh Boxing các kiểu dữ liệu tham trị.
4. **Kết nối trực tiếp vào mảng ký tự của TextMeshPro:** Sau khi dựng xong nội dung trong buffer, chúng ta gọi thẳng `SetCharArray(buffer, 0, length)` để hiển thị mà không sinh ra một đối tượng `string` nào.

---

## Kiến trúc thực tế và Bộ kiểm thử Unit Test (NUnit)

Để áp dụng các giải pháp trên vào một bài toán thực tế, chúng ta hãy xem xét hệ thống HUD cho một game Action RPG.

Trong bối cảnh này, nhân vật liên tục giao tranh, thanh máu biến động liên tục, số combo tăng giảm từng đòn đánh, và điểm kinh nghiệm nhảy số đều đặn. Yêu cầu đặt ra là: Hệ thống phải cập nhật hiển thị mượt mà ở 60 FPS, không sinh bất kỳ byte GC Alloc nào trong vòng lặp game, đồng thời không gây lãng phí chu kỳ CPU tái tạo mesh của TextMeshPro khi số liệu không đổi.

Để giải quyết trọn vẹn yêu cầu trên, chúng ta thiết kế 3 thành phần C# thuần khép kín:

1. `ZeroAllocNumberLookup`: Cache chuỗi số nguyên thông dụng để tái sử dụng ngay lập tức.
2. `ValueTextFormatter`: Bộ định dạng số nguyên trực tiếp vào mảng `char[]` buffer theo nguyên lý phân tích chữ số nhị phân, không cấp phát bộ nhớ.
3. `UiHudTextController`: Bộ điều phối trạng thái hiển thị UI, quản lý dirty check để chỉ kích hoạt cập nhật khi dữ liệu có sự thay đổi thực sự.

### Thiết kế bộ điều khiển UI HUD Zero-Alloc hoàn chỉnh

```csharp
using System;
using UnityEngine;

// Thành phần 1: Lookup Table cho các số nguyên thông dụng (0 - 999)
public static class ZeroAllocNumberLookup
{
    private static readonly string[] s_Table = new string[1000];

    static ZeroAllocNumberLookup()
    {
        for (int i = 0; i < s_Table.Length; i++)
        {
            s_Table[i] = i.ToString();
        }
    }

    public static string GetString(int value)
    {
        if ((uint)value < (uint)s_Table.Length)
        {
            return s_Table[value];
        }
        return value.ToString();
    }
}

// Thành phần 2: Bộ ghi trực tiếp số nguyên vào mảng char buffer không sinh GC Alloc
public static class ValueTextFormatter
{
    public static int FormatInt(int value, char[] buffer, int startIndex = 0)
    {
        if (buffer == null || startIndex < 0 || startIndex >= buffer.Length)
        {
            return 0;
        }

        if (value == 0)
        {
            buffer[startIndex] = '0';
            return 1;
        }

        int writeIndex = startIndex;
        long num = value;

        if (num < 0)
        {
            buffer[writeIndex++] = '-';
            num = -num;
        }

        // Đếm số chữ số
        long temp = num;
        int digitCount = 0;
        while (temp > 0)
        {
            digitCount++;
            temp /= 10;
        }

        if (writeIndex + digitCount > buffer.Length)
        {
            return 0; // Tràn bộ đệm
        }

        // Điền ký tự từ phải qua trái
        int currentPos = writeIndex + digitCount - 1;
        while (num > 0)
        {
            buffer[currentPos--] = (char)('0' + (num % 10));
            num /= 10;
        }

        return (writeIndex - startIndex) + digitCount;
    }
}

// Thành phần 3: Bộ điều phối cập nhật UI Text kèm cơ chế Dirty Check
public class UiHudTextController
{
    private int _lastHp = -1;
    private int _lastMaxHp = -1;
    private int _lastCombo = -1;

    private readonly char[] _hudBuffer = new char[64];

    public int LastHp => _lastHp;
    public int LastMaxHp => _lastMaxHp;
    public int LastCombo => _lastCombo;
    public char[] CurrentBuffer => _hudBuffer;

    // Cập nhật thanh máu: Trả về true nếu dữ liệu thực sự thay đổi và cần vẽ lại
    public bool TryUpdateHp(int currentHp, int maxHp, out string cachedHpStr, out string cachedMaxHpStr)
    {
        cachedHpStr = null;
        cachedMaxHpStr = null;

        // Dirty Check: Bỏ qua nếu dữ liệu không đổi, tránh ép TextMeshPro rebuild mesh
        if (currentHp == _lastHp && maxHp == _lastMaxHp)
        {
            return false;
        }

        _lastHp = currentHp;
        _lastMaxHp = maxHp;

        cachedHpStr = ZeroAllocNumberLookup.GetString(currentHp);
        cachedMaxHpStr = ZeroAllocNumberLookup.GetString(maxHp);
        return true;
    }

    // Cập nhật bộ đếm combo bằng cách ghi thẳng vào mảng char buffer
    public bool TryUpdateCombo(int combo, out int charLength)
    {
        charLength = 0;

        if (combo == _lastCombo)
        {
            return false;
        }

        _lastCombo = combo;
        charLength = ValueTextFormatter.FormatInt(combo, _hudBuffer, 0);
        return true;
    }
}
```

### Kiểm chứng chất lượng với Unit Test NUnit

Để đảm bảo các thuật toán định dạng ký tự và cơ chế Dirty Check hoạt động chuẩn xác 100% trong môi trường production, chúng ta thiết lập bộ kiểm thử tự động với các kịch bản thực tế:

```csharp
using NUnit.Framework;

[TestFixture]
public class ZeroAllocUiTests
{
    [Test]
    public void LookupTable_StandardRange_ReturnsPreallocatedString()
    {
        // Kiểm tra các giá trị thông dụng trong khoảng 0 - 999
        string str0 = ZeroAllocNumberLookup.GetString(0);
        string str100 = ZeroAllocNumberLookup.GetString(100);
        string str999 = ZeroAllocNumberLookup.GetString(999);

        Assert.AreEqual("0", str0);
        Assert.AreEqual("100", str100);
        Assert.AreEqual("999", str999);

        // Đảm bảo cùng một giá trị số luôn trả về đúng tham chiếu chuỗi tĩnh (Reference Equality)
        string str100Again = ZeroAllocNumberLookup.GetString(100);
        Assert.AreSame(str100, str100Again);
    }

    [Test]
    public void LookupTable_OutOfBounds_FallbackSafely()
    {
        // Kiểm tra xử lý biên ngoài khoảng mảng dự phòng
        string strNegative = ZeroAllocNumberLookup.GetString(-5);
        string strOverflow = ZeroAllocNumberLookup.GetString(1500);

        Assert.AreEqual("-5", strNegative);
        Assert.AreEqual("1500", strOverflow);
    }

    [Test]
    public void ValueTextFormatter_PositiveNumber_WritesCorrectChars()
    {
        char[] buffer = new char[16];
        int length = ValueTextFormatter.FormatInt(12345, buffer);

        Assert.AreEqual(5, length);
        Assert.AreEqual("12345", new string(buffer, 0, length));
    }

    [Test]
    public void ValueTextFormatter_ZeroAndNegative_WritesCorrectChars()
    {
        char[] buffer = new char[16];

        int zeroLen = ValueTextFormatter.FormatInt(0, buffer);
        Assert.AreEqual(1, zeroLen);
        Assert.AreEqual("0", new string(buffer, 0, zeroLen));

        int negLen = ValueTextFormatter.FormatInt(-850, buffer);
        Assert.AreEqual(4, negLen);
        Assert.AreEqual("-850", new string(buffer, 0, negLen));
    }

    [Test]
    public void UiHudController_DirtyCheck_AvoidsRedundantUpdates()
    {
        var controller = new UiHudTextController();

        // Lần đầu cập nhật: Cần vẽ lại
        bool firstUpdate = controller.TryUpdateHp(100, 100, out string hpStr, out string maxHpStr);
        Assert.IsTrue(firstUpdate);
        Assert.AreEqual("100", hpStr);
        Assert.AreEqual("100", maxHpStr);

        // Lần thứ hai gọi lại với cùng giá trị: Dirty check ngăn chặn thành công
        bool secondUpdate = controller.TryUpdateHp(100, 100, out string hpStr2, out string maxHpStr2);
        Assert.IsFalse(secondUpdate);
        Assert.IsNull(hpStr2);

        // Khi máu thay đổi: Kích hoạt vẽ lại
        bool thirdUpdate = controller.TryUpdateHp(85, 100, out string hpStr3, out string maxHpStr3);
        Assert.IsTrue(thirdUpdate);
        Assert.AreEqual("85", hpStr3);
    }
}
```

---

## Bảng so sánh các phương pháp xử lý String trên UI

Không có một phương pháp đơn lẻ nào là viên đạn bạc cho mọi tình huống. Tùy thuộc vào tần suất cập nhật và tính chất dữ liệu của từng phần tử UI, chúng ta đưa ra lựa chọn đánh đổi phù hợp:

| Phương pháp | Mức độ GC Alloc | Chi phí CPU | Bộ nhớ RAM tiêu tốn | Kịch bản sử dụng phù hợp |
| --- | --- | --- | --- | --- |
| **Cộng chuỗi `+` hoặc `$""`** | Rất cao (40 - 120 bytes / lần) | Thấp ở frame đơn, cao khi GC quét dồn | Thấp (chỉ tồn tại ngắn hạn) | UI tĩnh, popup xuất hiện 1 lần khi mở menu |
| **StringBuilder thông thường** | Vẫn sinh GC ở `.ToString()` | Trung bình | Thấp | Nối chuỗi nhiều dòng khi đọc file cấu hình, export log |
| **Lookup Table (Mảng điền sẵn)** | 0 bytes hoàn toàn | Siêu thấp (truy xuất mảng O(1)O(1)O(1)) | Tốn vài chục KB RAM tĩnh | Số nguyên có biên độ hẹp (HP 0-100, Timer 0-59, Ammo) |
| **TextMeshPro `SetText`** | 0 bytes hoàn toàn | Cần dirty check tránh ép rebuild mesh | Cực thấp | Điểm số, thanh máu, chỉ số thay đổi thường xuyên |
| **Struct Buffer / `ZString`** | 0 bytes hoàn toàn | Tối ưu hóa sâu cho IL2CPP | Thấp (mượn bộ đệm từ ArrayPool) | Combat log dồn dập, damage text nhảy liên tục mỗi frame |

---

---

## Đúc kết kinh nghiệm vận hành thực tế

Sau nhiều lần trực tiếp giải quyết các sự cố tụt khung hình trên những dự án game mobile lớn, mình rút ra 4 nguyên tắc cốt lõi khi làm việc với chuỗi và UI Text trong Unity:

1. **Không tin vào trực giác, hãy tin vào Profiler:** Đừng bao giờ nghĩ 1 KB hay 800 bytes mỗi frame là con số vô hại. Ở tốc độ 60 khung hình mỗi giây, sự tích lũy theo cấp số nhân sẽ biến những mảnh vụn nhỏ thành hàng trăm megabyte rác chỉ sau một thời gian ngắn.
2. **Hiểu rõ giới hạn của công cụ:** `StringBuilder` là công cụ rất tốt để xử lý ghép chuỗi phức tạp trong các logic tải dữ liệu hoặc xử lý file, nhưng nó không phải là giải pháp Zero-Alloc cho UI Text chừng nào chúng ta vẫn gọi `.ToString()`.
3. **Phân loại tần suất cập nhật UI:** Không phải phần tử UI nào cũng cần áp dụng Struct Buffer hay Lookup Table. Hãy khoanh vùng những thành phần thực sự chạy trong `Update`, tween chỉ số liên tục, hoặc combat log dồn dập để tập trung tối ưu trước.
4. **Cân bằng giữa GC Alloc và CPU Mesh Rebuild:** Đừng chỉ chăm chăm triệt tiêu rác bộ nhớ mà quên mất chi phí CPU. Khi sử dụng các hàm như `SetText` hay `SetCharArray` của TextMeshPro, luôn bọc bên ngoài một lớp Dirty Check để đảm bảo text mesh chỉ được tạo lại khi dữ liệu hiển thị thực sự có sự thay đổi.
