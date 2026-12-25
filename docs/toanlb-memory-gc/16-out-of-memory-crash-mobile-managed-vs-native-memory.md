---
title: "Out of Memory crash trên mobile: Đâu là nguyên nhân thật sự?"
url: https://toanlb.dev/posts/out-of-memory-crash-mobile-managed-vs-native-memory/
date: 2026-10-31
reading_time: "~20 phút đọc"
tags: [memory-garbage-collection]
---

# Out of Memory crash trên mobile: Đâu là nguyên nhân thật sự?

> Nguồn: https://toanlb.dev/posts/out-of-memory-crash-mobile-managed-vs-native-memory/  
> Ngày đăng: 31 Oct, 2026 • ~20 phút đọc

Có một kịch bản kinh điển mà hầu như đội ngũ phát triển game Unity nào cũng từng gặp phải khi bước vào giai đoạn thử nghiệm trên thiết bị thật. Trên máy tính phát triển và các dòng điện thoại cao cấp như iPhone 15 Pro hay Galaxy S24, game chạy cực kỳ mượt mà ở mức 60 FPS. Nhưng khi đưa bản build xuống các thiết bị tầm trung hoặc máy giá rẻ có dung lượng RAM vật lý từ 2GB đến 3GB, người chơi phản ánh một hiện tượng khó chịu: cứ chơi được khoảng 10 đến 15 phút, qua 2 hoặc 3 màn chơi, game bất ngờ biến mất và văng thẳng ra màn hình chính của điện thoại.

Khi mở Firebase Crashlytics, Sentry hay kiểm tra file log của ứng dụng, chúng ta ngỡ ngàng nhận ra: hoàn toàn không có một dòng crash log nào từ C#. Không có `NullReferenceException`, không có `IndexOutOfRangeException`, và cũng không có bất kỳ stack trace nào để lại dấu vết.

Phản xạ quen thuộc của không ít anh em lúc này là: *“Chắc do code C# sinh nhiều rác quá, Garbage Collector dọn không kịp làm đầy RAM nên bị crash!”*. Thế là cả đội lao vào tối ưu chuỗi string, loại bỏ LINQ, viết lại struct, và thậm chí chèn thêm các dòng lệnh `GC.Collect()` cưỡng bức giữa các màn chơi. Nhưng sau mọi nỗ lực đó, bản build mới vẫn tiếp tục văng app trên máy người chơi.

Tại sao game lại văng app không một dấu vết? Nếu bộ thu gom rác C# không phải là thủ phạm chính, thì nguyên nhân sâu xa của các cú crash Out of Memory (OOM) trên thiết bị di động nằm ở đâu?

---

## Cơ chế OOM Crash của hệ điều hành Mobile: Jetsam và LowMemoryKiller

Để hiểu vì sao crash log C# lại hoàn toàn trống trơn khi game bị văng, chúng ta cần nhìn vào cách thức hai hệ điều hành di động phổ biến nhất hiện nay xử lý khi hệ thống cạn kiệt bộ nhớ.

Khác với máy tính cá nhân vốn có các phân vùng swap file ảo hàng chục gigabyte trên ổ cứng để tạm thời chứa dữ liệu khi RAM quá tải, hệ điều hành di động (iOS và Android) **tuyệt đối không sử dụng swap memory xuống chip nhớ flash**. Việc liên tục ghi các trang nhớ động xuống bộ nhớ flash sẽ làm suy giảm tuổi thọ của chip nhớ NAND và gây ra những cú đóng băng khung hình nghiêm trọng. Do đó, khi RAM vật lý chạm ngưỡng nguy hiểm, hệ điều hành chỉ có một lựa chọn duy nhất: tiêu diệt các tiến trình đang chiếm dụng tài nguyên.

```mermaid
flowchart LR
    subgraph APP["1. Tiến Trình Game Unity"]
        direction TB
        A1["Managed Heap C# (50MB)"]
        A2["Native Engine C++ (850MB)"]
        A1 --- A2
    end

    subgraph OS["2. Cơ Chế Giám Sát OS"]
        direction TB
        O1["iOS: Jetsam Daemon"]
        O2["Android: LowMemoryKiller (LMK)"]
        O1 --- O2
    end

    subgraph ACTION["3. Hành Động Tiêu Diệt"]
        direction TB
        K1["Gửi tín hiệu SIGKILL (Signal 9)"]
        K2["Tiến trình bốc hơi tức thì"]
        K3["Không kịp ghi Crash Log C#"]
        K1 --> K2 --> K3
    end

    A2 -->|"Dirty Memory vượt trần"| OS
    OS -->|"Kích hoạt trảm app"| K1
```

### Trên Android: LowMemoryKiller và lmkd Daemon

Android quản lý các tiến trình theo thang điểm ưu tiên gọi là `oom_adj` hoặc `oom_score_adj`. Trên các phiên bản Android hiện đại (từ Android 9/10 trở lên), kernel phối hợp cùng daemon không gian người dùng mang tên **lmkd (Low Memory Killer Daemon)**, liên tục theo dõi áp lực bộ nhớ thông qua cơ chế PSI (Pressure Stall Information). Khi dung lượng RAM tự do của hệ thống rơi xuống dưới các ngưỡng an toàn định sẵn, `lmkd` sẽ lập tức quét qua danh sách các ứng dụng đang chạy. Ứng dụng nào có mức chiếm dụng Dirty Memory cao và độ ưu tiên thấp sẽ bị kernel gửi thẳng tín hiệu `SIGKILL` (Signal 9).

### Trên iOS: Jetsam Daemon

Apple áp dụng một chính sách quản lý bộ nhớ còn khắt khe hơn. Trên iOS, tiến trình hệ thống mang tên **Jetsam** duy trì một hạn mức bộ nhớ cứng (memory limit) cho từng dòng thiết bị. Chẳng hạn trên một chiếc iPhone có 3GB RAM vật lý, Jetsam có thể quy định hạn mức tối đa cho một tiến trình người dùng chỉ vào khoảng 1.2GB đến 1.4GB Dirty Memory. Khi ứng dụng vượt qua ngưỡng cảnh báo, Jetsam sẽ gửi tín hiệu memory warning. Nếu ứng dụng không lập tức hạ thấp lượng RAM chiếm dụng, Jetsam sẽ phát tín hiệu kết thúc cưỡng bức `EXC_CRASH (SIGKILL)` với lý do `per-process-limit`.

### Tại sao C# không thể bắt được lỗi này?

Tín hiệu `SIGKILL` là một chỉ thị cấp nhân hệ điều hành (kernel-level termination). Nó không phải là một Exception phần mềm được ném ra từ máy ảo Mono hay IL2CPP. Khi kernel gửi `SIGKILL`, toàn bộ không gian địa chỉ và luồng thực thi của game bị giải phóng ngay lập tức trong vòng một phần nghìn giây.

Chính vì vậy:

- Khối `try ... catch` trong C# hoàn toàn vô hiệu.
- Khối `finally` hay hàm `OnApplicationQuit()` không bao giờ được gọi.
- Crashlytics, Sentry hay bộ ghi log của Unity không có cơ hội thực thi để lưu lại stack trace.

---

## Bản chất 3 tầng bộ nhớ của game Unity

Khi phân tích nguyên nhân cạn kiệt bộ nhớ, một sai lầm phổ biến là quy đồng mọi loại bộ nhớ trong game thành một khối duy nhất. Trên thực tế, bộ nhớ của một ứng dụng Unity được chia thành ba tầng tách biệt với các đặc tính vận hành hoàn toàn khác nhau:

```mermaid
flowchart LR
    subgraph TIER1["Tầng 1: Managed Heap (C#)"]
        direction TB
        M1["Class, String, List, Struct Boxed"]
        M2["Dọn dẹp tự động bởi Boehm GC"]
        M3["Quy mô: 50MB - 150MB"]
        M1 --> M2 --> M3
    end

    subgraph TIER2["Tầng 2: C# Unmanaged (NativeArray)"]
        direction TB
        U1["Unity.Collections trong Job System"]
        U2["Cấp phát qua Native Allocators"]
        U3["Bắt buộc Dispose thủ công"]
        U1 --> U2 --> U3
    end

    subgraph TIER3["Tầng 3: Native Engine (C++)"]
        direction TB
        N1["Textures, Meshes, Audio, Shaders"]
        N2["Engine C++ quản lý trực tiếp"]
        N3["Quy mô: 75% - 90% Tổng RAM"]
        N1 --> N2 --> N3
    end

    TIER1 -.->|"Chủ yếu gây drop frame"| TIER2
    TIER2 -.->|"90% nguyên nhân OOM Crash"| TIER3
```

### 1. Managed Heap của C#

Đây là vùng nhớ được quản lý bởi máy ảo Mono hoặc IL2CPP và chịu sự kiểm soát của [Boehm GC](https://toanlb.dev/posts/tai-sao-gc-da-thu-gom-nhung-ram-khong-giam-heap-fragmentation/). Nơi đây lưu trữ tất cả các đối tượng C#: thể hiện của các class, chuỗi string, danh sách `List<T>`, mảng mảng, và các struct bị boxing.

Rất nhiều lập trình viên đổ lỗi cho tầng này khi game bị văng. Nhưng thực tế trong môi trường sản xuất, Managed Heap trên mobile thường chỉ dao động từ **50MB đến 150MB**. Nếu code C# của chúng ta sinh nhiều rác tạm thời trong vòng lặp game, hậu quả trực tiếp là GC phải chạy liên tục, gây ra hiện tượng drop FPS và tạo ra các đợt GC spike khó chịu do Stop-the-World. Rất hiếm khi một game mobile có Managed Heap tự phình to vượt quá 1GB để kích hoạt Jetsam hay LMK, trừ phi có một mảng tĩnh khổng lồ bị rò rỉ.

### 2. C# Unmanaged Memory (Vùng nhớ unmanaged trong C#)

Đây là tầng trung gian rất dễ bị lãng quên. Khi chúng ta sử dụng các cấu trúc dữ liệu hiệu năng cao trong namespace `Unity.Collections` phục vụ C# Job System hoặc tính toán song song (như `NativeArray<T>`, `NativeSlice<T>`, `NativeList<T>`, `NativeHashMap`), các cấu trúc này được cấp phát thẳng vào bộ nhớ Native thông qua các Allocator của Unity (`Allocator.Persistent`, `Allocator.TempJob`).

Vùng nhớ này **hoàn toàn không chịu sự quản lý của Garbage Collector**. Nếu chúng ta khởi tạo một `NativeArray` với `Allocator.Persistent` mà quên gọi phương thức `Dispose()`, vùng nhớ đó sẽ tồn tại vĩnh viễn và trở thành một lỗ rò rỉ bộ nhớ native âm thầm.

### 3. Native Memory (Bộ nhớ Engine C++)

Unity Engine về bản chất là một engine được viết bằng C++. Toàn bộ những tài nguyên nặng nhất của một tựa game đều cư ngụ ở tầng Native Memory này:

- Toàn bộ dữ liệu đồ họa: Textures, Sprite Sheets, RenderTextures, Cubemaps.
- Dữ liệu hình học: Vertex Buffers, Index Buffers của các Meshes.
- Dữ liệu âm thanh: Toàn bộ sample âm thanh giải nén của các Audio Clips.
- Mã nhị phân của Shader, Animation clips, Physics broadphase trees, và các bộ đệm lệnh đồ họa.

Tầng này được engine quản lý trực tiếp bằng các bộ cấp phát bộ nhớ C++, **hoàn toàn không có bộ thu gom rác tự động nào can thiệp**. Kinh nghiệm thực tế từ các dự án thương mại cho thấy: **Native Engine Memory chiếm từ 75% đến 90% tổng dung lượng RAM của một game mobile**. Đây chính là chiến trường thực sự nơi diễn ra 90% các vụ văng app do Out of Memory!

---

## Bốn thủ phạm Native Memory âm thầm bóp nghẹt RAM

Nếu Native Memory là nơi chứa phần lớn dung lượng bộ nhớ của game, thì những sai lầm kỹ thuật nào thường khiến tầng này phình to mất kiểm soát? Dưới đây là 4 thủ phạm phổ biến nhất trong các dự án thực tế.

### Thủ phạm 1: Textures không nén hoặc nén sai định dạng

Textures luôn là thành phần ngốn nhiều RAM nhất trong bất kỳ tựa game nào. Một sai lầm kinh điển là giữ nguyên định dạng không nén (RGBA 32-bit) cho các texture trên mobile.

Hãy làm một phép tính cụ thể:

- Một tấm texture kích thước `2048 x 2048` ở định dạng RGBA 32-bit (mỗi pixel tốn 4 bytes): 2048×2048×4 bytes=16.777.216 bytes≈16MB2048 \times 2048 \times 4 \text{ bytes} = 16.777.216 \text{ bytes} \approx 16\text{MB}2048×2048×4 bytes=16.777.216 bytes≈16MB
- Nếu texture này bật tính năng tạo Mipmap, engine cần lưu trữ thêm các cấp độ phân giải nhỏ hơn (tăng thêm khoảng 33% dung lượng): 16MB×1.33≈21.3MB RAM16\text{MB} \times 1.33 \approx 21.3\text{MB RAM}16MB×1.33≈21.3MB RAM
- Ngược lại, nếu chúng ta nén texture đó sang chuẩn nén đồ họa di động hiện đại **[ASTC 6x6](https://toanlb.dev/posts/tai-sao-chon-astc-6x6-block-compression-mobile/)** (khoảng 3.56 bits trên mỗi pixel): Cùng tấm texture đó sau khi có cả Mipmap chỉ chiếm khoảng **2.4MB RAM**, nhẹ hơn gần 9 lần!

Chỉ cần một vài màn hình UI lớn chứa hàng chục tấm sprite atlas hoặc hình nền splash screen không được thiết lập nén đúng chuẩn, Native RAM của game có thể dễ dàng vọt lên 400MB đến 600MB chỉ trong chớp mắt.

### Thủ phạm 2: Quên tắt cờ “Read/Write Enabled”

Trong tab Inspector của Texture và Mesh, Unity cung cấp một tùy chọn có tên **Read/Write Enabled**.

Mặc định khi cờ này được bật:

- Engine sẽ tải dữ liệu tài nguyên vào bộ nhớ đồ họa của GPU (VRAM) để phục vụ cho việc render.
- Đồng thời, engine buộc phải giữ lại **thêm một bản sao y hệt trong bộ nhớ Native của CPU**, nhằm cho phép code C# có thể gọi các hàm như `Texture2D.GetPixel()`, `Texture2D.SetPixels()`, hoặc truy cập mảng đỉnh `Mesh.vertices`.

Hậu quả là dung lượng RAM của texture hoặc mesh đó bị **nhân đôi** ngay lập tức. Trừ phi chúng ta thực sự có nhu cầu can thiệp chỉnh sửa dữ liệu mesh hoặc texture bằng code C# lúc runtime (ví dụ tính toán biến dạng địa hình theo thời gian thực), việc để cờ `Read/Write Enabled` bật là một sự lãng phí tài nguyên Native vô cùng tai hại.

### Thủ phạm 3: Audio Clips để chế độ “Decompress On Load”

Âm thanh là một “sát thủ thầm lặng” khác đối với bộ nhớ Native.

Một tệp nhạc nền BGM dài 3 phút được nén dưới định dạng MP3 hoặc OGG Vorbis có thể chỉ chiếm khoảng 3MB dung lượng khi lưu trữ trên ổ đĩa. Tuy nhiên, nếu trong phần cấu hình Asset Import Settings, chúng ta để tùy chọn **Load Type** mặc định là **Decompress On Load**:

- Khi scene nạp vào, Unity sẽ giải nén toàn bộ tệp âm thanh này thành luồng dữ liệu sóng âm thuần PCM 16-bit stereo với tần số lấy mẫu 44.1kHz.
- Dữ liệu PCM không nén trong Native RAM sẽ tiêu tốn: 3 phuˊt×60 giaˆy×44.100 samples/giaˆy×2 channels×2 bytes≈31.7MB RAM!3 \text{ phút} \times 60 \text{ giây} \times 44.100 \text{ samples/giây} \times 2 \text{ channels} \times 2 \text{ bytes} \approx 31.7\text{MB RAM!}3 phuˊt×60 giaˆy×44.100 samples/giaˆy×2 channels×2 bytes≈31.7MB RAM!

Chỉ cần hai bài nhạc nền được nạp song song, Native RAM đã mất toi hơn 60MB.

**Quy tắc thiết lập chuẩn:**

- Các tệp nhạc nền dài (> 5 đến 10 giây): Bắt buộc chọn **Streaming** (đọc từng đoạn nhỏ trực tiếp từ đĩa khi phát) hoặc **Compressed In Memory** (giữ nguyên dữ liệu nén trong RAM, chỉ giải mã một lượng nhỏ khi loa phát).
- Chỉ những hiệu ứng âm thanh ngắn (SFX dưới 2 giây như tiếng súng, tiếng click nút UI) mới nên dùng **Decompress On Load** để đạt độ phản hồi tức thì với độ trễ bằng 0.

### Thủ phạm 4: Rò rỉ Native Asset và cái bẫy “Managed Shell”

Đây là hiểu lầm kiến trúc phổ biến nhất giữa ranh giới C# và C++ trong Unity Engine.

Trong mã nguồn C#, khi chúng ta khai báo một biến `Texture2D myTexture`, bản thân biến này trên Managed Heap chỉ là một “vỏ bọc” rất nhẹ (Managed Shell), bên trong chỉ chứa một con trỏ kiểu `IntPtr` trỏ xuống đối tượng C++ thực sự của Unity Engine nằm ở Native Memory.

```mermaid
flowchart LR
    subgraph MANAGED["Managed Heap C#"]
        direction TB
        S1["Biến Static / Singleton / Delegate"]
        S2["Managed Shell: Texture2D (Chỉ vài chục bytes)"]
        S1 -->|"Giữ tham chiếu ngầm"| S2
    end

    subgraph NATIVE["Native Engine Memory C++"]
        direction TB
        N1["Native Object C++: Texture2D"]
        N2["Pixel Buffer Chưa Nén (50MB)"]
        N1 --- N2
    end

    S2 -->|"Con trỏ IntPtr neo giữ"| N1
```

Nếu một script C# đăng ký lắng nghe một static event nhưng quên hủy đăng ký (`-=`) khi đổi scene, biến Managed Shell `myTexture` sẽ không bao giờ được GC thu gom. Và chừng nào vỏ bọc C# còn sống, engine C++ bên dưới **sẽ không bao giờ giải phóng đối tượng Native 50MB tương ứng!**

Nguy hiểm hơn, kể cả khi chúng ta gán `myTexture = null;` trong code C#, bộ nhớ Native của texture đó **vẫn không hề được giải phóng ngay lập tức**. Engine C++ chỉ thực sự dỡ bỏ tài nguyên khi chúng ta chủ động kích hoạt quy trình giải phóng tài nguyên:

- Gọi `Resources.UnloadUnusedAssets()`.
- Hoặc giải phóng thông qua cơ chế đếm tham chiếu ([Reference Counting](https://toanlb.dev/posts/addressables-reference-counting-vi-sao-destroy-khong-giai-phong-ram/)) của [Addressables](https://toanlb.dev/posts/resources-assetbundle-sang-addressables-thay-doi-cong-cu-hay-tu-duy/): `Addressables.Release(handle)`.

---

## Giải pháp kiến trúc: Quản lý vòng đời tài nguyên và Unmanaged Buffer an toàn

Để triệt tiêu nguy cơ văng app do OOM, chúng ta cần một cơ chế kiến trúc chặt chẽ nhằm:

1. Đảm bảo mọi vùng nhớ C# unmanaged (`NativeArray`) đều được quản lý theo mô hình RAII với cơ chế giải phóng an toàn tuyệt đối.
2. Thiết lập quy trình quản lý vòng đời tài nguyên Native, chủ động theo dõi và giải phóng các asset khi hoàn thành nhiệm vụ.

Hãy xem xét một bối cảnh thực tế trong một tựa game **Action RPG Swarm Survivor**.

Trong mỗi đợt tấn công của quái vật, hệ thống cần tính toán tọa độ phân bố cho hàng ngàn viên đạn và quái vật thông qua C# Job System sử dụng `NativeArray<Vector3>`. Đồng thời, hệ thống nạp các texture hiệu ứng kỹ năng đặc biệt cho đợt quái đó. Nếu `NativeArray` bị quên gọi `Dispose()`, hoặc texture kỹ năng bị neo giữ tham chiếu sau khi đợt quái kết thúc, lượng Native RAM rò rỉ sẽ tích tụ sau mỗi đợt chơi và chắc chắn dẫn tới cú văng app không dấu vết sau 15 phút.

### Triển khai hệ thống quản lý bộ nhớ Unmanaged an toàn

Dưới đây là mã nguồn C# thể hiện kiến trúc quản lý vùng đệm unmanaged an toàn theo chuẩn RAII, kết hợp với bộ điều phối theo dõi tài nguyên Native và tính toán mức tiêu thụ bộ nhớ:

```csharp
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

// Struct wrapper quản lý an toàn vùng nhớ unmanaged ngoài Managed Heap theo chuẩn RAII.
// Lưu ý: Struct này minh họa nguyên lý quản lý bộ nhớ unmanaged trong C# thuần.
// Trong môi trường Unity Job System thực tế, anh em sử dụng Unity.Collections.NativeArray<T> có sẵn AtomicSafetyHandle.
public struct NativeMemoryBuffer<T> : IDisposable where T : unmanaged
{
    private IntPtr _pointer;
    private int _length;
    private bool _isDisposed;

    public bool IsCreated => _pointer != IntPtr.Zero && !_isDisposed;
    public int Length => _length;
    public unsafe int ByteSize => _length * sizeof(T);

    public unsafe T this[int index]
    {
        get
        {
            if (!IsCreated) throw new ObjectDisposedException(nameof(NativeMemoryBuffer<T>));
            if (index < 0 || index >= _length) throw new ArgumentOutOfRangeException(nameof(index));
            return *(T*)((byte*)_pointer.ToPointer() + index * sizeof(T));
        }
        set
        {
            if (!IsCreated) throw new ObjectDisposedException(nameof(NativeMemoryBuffer<T>));
            if (index < 0 || index >= _length) throw new ArgumentOutOfRangeException(nameof(index));
            *(T*)((byte*)_pointer.ToPointer() + index * sizeof(T)) = value;
        }
    }

    public unsafe NativeMemoryBuffer(int length)
    {
        if (length <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length), "Độ dài mảng unmanaged phải lớn hơn 0");
        }

        _length = length;
        int totalBytes = length * sizeof(T);
        // Cấp phát trực tiếp vào bộ nhớ unmanaged của hệ thống
        _pointer = Marshal.AllocHGlobal(totalBytes);
        _isDisposed = false;
    }

    public void Dispose()
    {
        if (!_isDisposed && _pointer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_pointer);
            _pointer = IntPtr.Zero;
            _isDisposed = true;
        }
    }
}

// Mô tả siêu dữ liệu của một tài nguyên Native trong Unity Engine
public class NativeAssetDescriptor
{
    public string Name { get; }
    public int Width { get; }
    public int Height { get; }
    public string Format { get; }
    public bool ReadWriteEnabled { get; }
    public bool HasMipmaps { get; }

    public NativeAssetDescriptor(string name, int width, int height, string format, bool readWriteEnabled, bool hasMipmaps)
    {
        Name = name;
        Width = width;
        Height = height;
        Format = format;
        ReadWriteEnabled = readWriteEnabled;
        HasMipmaps = hasMipmaps;
    }

    // Tính toán dung lượng Native RAM thực tế bị chiếm dụng
    public long CalculateMemoryUsage()
    {
        double bitsPerPixel = Format == "ASTC_6x6" ? 3.56 : 32.0;
        double rawBytes = (Width * Height * bitsPerPixel) / 8.0;

        // Nếu bật Mipmaps, cộng thêm khoảng 33% dung lượng
        if (HasMipmaps)
        {
            rawBytes *= 1.3333333333333333;
        }

        long totalBytes = (long)Math.Ceiling(rawBytes);

        // Nếu bật Read/Write Enabled, dữ liệu bị nhân đôi trên cả CPU Native RAM và GPU VRAM
        if (ReadWriteEnabled)
        {
            totalBytes *= 2;
        }

        return totalBytes;
    }
}

// Bộ điều phối theo dõi và dỡ bỏ tài nguyên Native để chống rò rỉ bộ nhớ
public class NativeAssetLifecycleTracker
{
    private readonly Dictionary<string, NativeAssetDescriptor> _activeAssets = new();

    public int TrackedAssetCount => _activeAssets.Count;

    public long TotalNativeBytes
    {
        get
        {
            long sum = 0;
            foreach (var asset in _activeAssets.Values)
            {
                sum += asset.CalculateMemoryUsage();
            }
            return sum;
        }
    }

    public void RegisterAsset(NativeAssetDescriptor asset)
    {
        if (asset == null) throw new ArgumentNullException(nameof(asset));
        _activeAssets[asset.Name] = asset;
    }

    public bool UnregisterAsset(string assetName)
    {
        return _activeAssets.Remove(assetName);
    }

    public void UnloadAllUnusedAssets()
    {
        _activeAssets.Clear();
    }
}
```

### Bộ kiểm thử tự động với NUnit

Để minh chứng tính an toàn của cấu trúc unmanaged và tính chính xác của bộ theo dõi tài nguyên, chúng ta xây dựng khối Unit Test toàn diện:

```csharp
using System;
using NUnit.Framework;

[TestFixture]
public class NativeMemoryManagementTests
{
    private NativeAssetLifecycleTracker _tracker;

    [SetUp]
    public void SetUp()
    {
        _tracker = new NativeAssetLifecycleTracker();
    }

    [Test]
    public void NativeMemoryBuffer_AllocateAndDispose_ManagesLifecycleAccurately()
    {
        // Kịch bản tiêu chuẩn: Cấp phát mảng unmanaged 1000 phần tử kiểu float
        var buffer = new NativeMemoryBuffer<float>(1000);
        Assert.IsTrue(buffer.IsCreated);
        Assert.AreEqual(1000, buffer.Length);
        Assert.AreEqual(4000, buffer.ByteSize);

        // Ghi thử dữ liệu vào vùng nhớ unmanaged qua indexer
        buffer[0] = 42.5f;
        Assert.AreEqual(42.5f, buffer[0]);

        // Giải phóng vùng nhớ unmanaged an toàn
        buffer.Dispose();
        Assert.IsFalse(buffer.IsCreated);
    }

    [Test]
    public void NativeMemoryBuffer_DoubleDispose_DoesNotThrowException()
    {
        // Kịch bản biên: Kiểm tra an toàn chống lỗi double-free
        var buffer = new NativeMemoryBuffer<int>(64);
        Assert.IsTrue(buffer.IsCreated);

        buffer.Dispose();
        Assert.IsFalse(buffer.IsCreated);

        // Gọi Dispose lần 2 không được làm sập ứng dụng
        Assert.DoesNotThrow(() => buffer.Dispose());
    }

    [Test]
    public void NativeMemoryBuffer_ZeroOrNegativeLength_ThrowsArgumentOutOfRangeException()
    {
        // Kịch bản biên: Độ dài cấp phát không hợp lệ
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            var invalidBuffer = new NativeMemoryBuffer<int>(0);
        });

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            var negativeBuffer = new NativeMemoryBuffer<int>(-50);
        });
    }

    [Test]
    public void NativeAssetDescriptor_RGBA32vsASTC6x6_DemonstratesMassiveMemoryReduction()
    {
        // Kiểm chứng tính toán: Texture 2048x2048 có Mipmap
        var uncompressedTexture = new NativeAssetDescriptor("UI_Atlas_RGBA32", 2048, 2048, "RGBA32", false, true);
        var astcTexture = new NativeAssetDescriptor("UI_Atlas_ASTC", 2048, 2048, "ASTC_6x6", false, true);

        long uncompressedBytes = uncompressedTexture.CalculateMemoryUsage();
        long astcBytes = astcTexture.CalculateMemoryUsage();

        // RGBA 32-bit: ~22.3MB
        Assert.GreaterOrEqual(uncompressedBytes, 22_000_000);

        // ASTC 6x6: ~2.49MB (nhẹ hơn gần 9 lần)
        Assert.LessOrEqual(astcBytes, 2_600_000);
        Assert.Greater((double)uncompressedBytes / astcBytes, 8.0);
    }

    [Test]
    public void NativeAssetDescriptor_ReadWriteEnabled_DoublesMemoryConsumption()
    {
        // Bật Read/Write Enabled làm nhân đôi dung lượng chiếm dụng
        var normalTexture = new NativeAssetDescriptor("Character_Mesh_Tex", 1024, 1024, "RGBA32", false, false);
        var readWriteTexture = new NativeAssetDescriptor("Character_Mesh_Tex", 1024, 1024, "RGBA32", true, false);

        long normalBytes = normalTexture.CalculateMemoryUsage();
        long readWriteBytes = readWriteTexture.CalculateMemoryUsage();

        Assert.AreEqual(normalBytes * 2, readWriteBytes);
    }

    [Test]
    public void NativeAssetLifecycleTracker_RegisterAndUnload_MaintainsAccurateTracking()
    {
        var tex1 = new NativeAssetDescriptor("Bg_Menu", 1024, 1024, "RGBA32", false, false);
        var tex2 = new NativeAssetDescriptor("Bg_Game", 1024, 1024, "RGBA32", false, false);

        _tracker.RegisterAsset(tex1);
        _tracker.RegisterAsset(tex2);

        Assert.AreEqual(2, _tracker.TrackedAssetCount);
        Assert.AreEqual(tex1.CalculateMemoryUsage() + tex2.CalculateMemoryUsage(), _tracker.TotalNativeBytes);

        // Dỡ bỏ một tài nguyên
        _tracker.UnregisterAsset("Bg_Menu");
        Assert.AreEqual(1, _tracker.TrackedAssetCount);
        Assert.AreEqual(tex2.CalculateMemoryUsage(), _tracker.TotalNativeBytes);

        // Dỡ bỏ toàn bộ
        _tracker.UnloadAllUnusedAssets();
        Assert.AreEqual(0, _tracker.TrackedAssetCount);
        Assert.AreEqual(0, _tracker.TotalNativeBytes);
    }
}
```

---

## Bảng so sánh Trade-off giữa các chiến lược tối ưu tài nguyên

Tối ưu hóa bộ nhớ luôn là bài toán cân bằng giữa dung lượng RAM, chất lượng hình ảnh và tải xử lý của CPU. Bảng dưới đây tổng hợp các đánh đổi thực tế:

| Khía cạnh kỹ thuật | Lựa chọn tiết kiệm RAM | Lựa chọn mặc định / Tốn RAM | Đánh đổi kỹ thuật thực tế |
| --- | --- | --- | --- |
| **Nén Texture** | ASTC 6x6 hoặc ASTC 8x8 | RGBA 32-bit không nén | Giảm từ 70% đến 85% RAM; chấp nhận giảm nhẹ độ nét ở các chi tiết viền rất nhỏ |
| **Cờ Read/Write** | Tắt cờ `Read/Write Enabled` | Bật cờ `Read/Write Enabled` | Tiết kiệm 50% RAM của asset; không thể gọi `GetPixels()` từ C# lúc runtime |
| **Chế độ nạp Audio** | `Streaming` cho nhạc nền BGM | `Decompress On Load` cho BGM | Tiết kiệm 30MB - 50MB RAM mỗi bài; tốn thêm một lượng nhỏ CPU để giải mã khi phát |
| **Vùng nhớ Unmanaged** | `NativeMemoryBuffer<T>` (RAII) | Cấp phát mảng C# Heap thông thường | Mô hình hóa cơ chế giải phóng của NativeArray/Unmanaged buffer; bắt buộc quản lý `Dispose()` thủ công |

---

## Quy trình Profiling chuẩn xác để trị dứt điểm OOM Crash

Khi một tựa game gặp sự cố văng app trên thiết bị thật, đây là quy trình 3 bước mà anh em lập trình viên nên thực hiện thay vì đoán mò:

```mermaid
flowchart LR
    subgraph STEP1["1. Đọc Log Hệ Điều Hành"]
        direction TB
        L1["iOS: Trích xuất Jetsam Crash Report"]
        L2["Android: Lọc logcat tag 'lowmemorykiller'"]
        L1 --- L2
    end

    subgraph STEP2["2. Soi Unity Memory Profiler"]
        direction TB
        M1["Chụp Snapshot lúc cao trào"]
        M2["Lọc xem tab 'Native Memory'"]
        M3["Xếp hạng Texture2D & AudioClips"]
        M1 --> M2 --> M3
    end

    subgraph STEP3["3. Xử Lý Tận Gốc"]
        direction TB
        F1["Chuyển chuẩn nén sang ASTC"]
        F2["Tắt Read/Write Enabled toàn bộ"]
        F3["Đổi BGM sang Streaming"]
        F1 --> F2 --> F3
    end

    STEP1 --> STEP2 --> STEP3
```

1. **Xác nhận nguyên nhân crash từ hệ điều hành:**
  - Trên iOS: Vào mục *Settings > Privacy & Security > Analytics & Improvements > Analytics Data*, tìm các tệp báo cáo có tên bắt đầu bằng `JetsamEvent-...`. Mở tệp ra, nếu thấy trường `reason: "per-process-limit"` nằm bên dưới tên bundle của game, điều đó khẳng định chắc chắn 100% game bị hệ điều hành tiêu diệt do vượt trần RAM.
  - Trên Android: Kết nối thiết bị qua Android Studio hoặc terminal, chạy lệnh `adb logcat | grep -i lowmemorykiller` để xác nhận LMK đã can thiệp bắn `SIGKILL` cho tiến trình.
2. **Soi kỹ tầng Native trong Unity Memory Profiler:**
  - Bật Unity Memory Profiler (phiên bản package chính thức).
  - Chụp một Snapshot ngay tại thời điểm chuẩn bị xảy ra crash.
  - Không nhìn vào đồ thị CPU hay GC Alloc. Hãy click thẳng vào phân loại **Native Memory**, lọc theo dung lượng giảm dần:
    - Kiểm tra danh sách **Texture2D**: Có tấm texture nào đang ở định dạng `RGBA32` hoặc `ARGB32` với dung lượng hàng chục megabyte hay không?
    - Kiểm tra danh sách **AudioClip**: Có tệp nhạc nền nào đang hiển thị dung lượng 30MB đến 40MB do chọn nhầm `Decompress On Load` hay không?
3. **Thực thi chốt chặn kỹ thuật:**
  - Cấu hình Preset Import Settings trong Unity Editor để tự động áp dụng chuẩn nén ASTC và tắt `Read/Write Enabled` cho toàn bộ thư mục asset mới.
  - Sử dụng Addressables để quản lý nạp và dỡ bỏ tài nguyên theo từng màn chơi một cách tuần tự, đảm bảo không có texture hay audio clip nào bị “bỏ quên” trong Native RAM khi chuyển cảnh.

---

## Đúc kết kinh nghiệm

- Văng app đột ngột trên mobile không để lại crash log trong C# hầu như luôn là chỉ dấu của một cú tiêu diệt cưỡng chế (`SIGKILL`) từ Jetsam hoặc LowMemoryKiller do vượt trần bộ nhớ vật lý.
- Cấp phát rác trên C# Managed Heap chỉ là nguyên nhân chính gây giật lag và tụt khung hình, rất hiếm khi trực tiếp gây ra cú văng app OOM.
- Chiến trường thực sự của bộ nhớ game mobile nằm ở **Native Engine Memory** (chiếm 75% đến 90% tổng dung lượng).
- Hãy luôn cảnh giác với 4 chiếc bẫy: texture không nén đúng chuẩn, cờ `Read/Write Enabled` bị bật vô cớ, nhạc nền giải nén sẵn toàn bộ ra RAM, và các vỏ bọc Managed Shell neo giữ tài nguyên Native không chịu giải phóng.
- Đo đạc chính xác bằng Unity Memory Profiler và đối chiếu log hệ điều hành là con đường duy nhất để giải quyết dứt điểm các ca OOM crash trên mọi thiết bị di động.
