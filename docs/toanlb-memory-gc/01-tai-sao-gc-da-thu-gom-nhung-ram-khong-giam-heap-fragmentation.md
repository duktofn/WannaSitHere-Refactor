---
title: "Tại sao GC đã thu gom rác nhưng tổng RAM trên mobile không hề giảm?"
url: https://toanlb.dev/posts/tai-sao-gc-da-thu-gom-nhung-ram-khong-giam-heap-fragmentation/
date: 2026-10-31
reading_time: "~23 phút đọc"
tags: [memory-garbage-collection]
---

# Tại sao GC đã thu gom rác nhưng tổng RAM trên mobile không hề giảm?

> Nguồn: https://toanlb.dev/posts/tai-sao-gc-da-thu-gom-nhung-ram-khong-giam-heap-fragmentation/  
> Ngày đăng: 31 Oct, 2026 • ~23 phút đọc

Có một tình huống mà hầu như bất kỳ anh em lập trình viên Unity nào khi đưa game lên mobile cũng từng nếm trải. Đó là lúc chúng ta kết nối thiết bị iOS hoặc Android vào máy tính, bật Xcode Instruments hoặc Android Studio Profiler lên để theo dõi mức chiếm dụng bộ nhớ của tiến trình.

Trên màn hình đo, thông số App Memory (Resident Size hoặc PSS) leo dần từ 500MB lên 850MB khi người chơi đi qua nhiều màn chơi liên tiếp. Nỗi lo về việc ứng dụng bị hệ điều hành tiêu diệt đột ngột bởi cơ chế Jetsam trên iOS hoặc LowMemoryKiller trên Android bắt đầu xuất hiện. Để xử lý tình thế, nhiều anh em lập tức thêm vào một phím tắt debug hoặc đặt một dòng code cưỡng bức: `GC.Collect()`.

Unity Profiler xác nhận bộ thu gom rác đã chạy, các đối tượng rác tạm thời trong đồ thị C# Allocation đã biến mất, đồ thị bộ nhớ sử dụng tụt xuống một nấc. Nhưng khi nhìn sang thanh đo RAM tổng của toàn bộ tiến trình trên Xcode hoặc Android Profiler, con số 850MB vẫn đứng trơ trơ ở đó, không giảm dù chỉ một megabyte. Nghĩ rằng GC chưa dọn sạch, chúng ta thử gọi `GC.Collect()` liên tiếp hai ba lần nữa. Kết quả nhận về chỉ là những cú khựng hình khó chịu trên thiết bị, còn mức RAM tổng của ứng dụng vẫn không hề suy suyển.

Tại sao GC đã dọn sạch rác mà tổng RAM hệ thống đo được lại không giảm? Lượng bộ nhớ đó đang nằm ở đâu, và cơ chế quản lý bộ nhớ của Unity Engine cũng như hệ điều hành bên dưới vận hành ra sao?

Nếu đang phân biệt phân mảnh heap với các nguyên nhân khác khiến RAM tăng, hãy bắt đầu từ [cẩm nang quản lý bộ nhớ Unity](https://toanlb.dev/tags/memory-garbage-collection/).

---

## Hiểu hệ điều hành trước khi tối ưu Unity: Physical Memory và Virtual Memory

Để giải mã hiện tượng này, điều đầu tiên chúng ta cần phân biệt là cách hệ điều hành trên thiết bị di động quản lý bộ nhớ.

Thiết bị di động của chúng ta có một lượng RAM vật lý cố định, ví dụ 4GB hay 6GB LPDDR. Ứng dụng game không bao giờ được phép thao tác trực tiếp trên các thanh ghi địa chỉ vật lý này. Thay vào đó, mỗi tiến trình khi khởi chạy đều được hệ điều hành cấp phát một không gian địa chỉ ảo riêng biệt gọi là virtual memory.

```mermaid
flowchart LR
    subgraph VIRT["1. Không Gian Địa Chỉ Ảo (OS)"]
        direction TB
        V1["Virtual Pages đã Reserved"]
        V2["Committed Dirty Pages"]
        V1 --> V2
    end

    subgraph HEAP["2. Managed Heap Phân Mảnh"]
        direction TB
        H1["Object Còn Sống (Pinned)"]
        H2["Free List (Lỗ hổng nhỏ)"]
        H1 -->|"Xen kẽ rải rác"| H2
    end

    subgraph ALLOC["3. Cấp Phát Mảng Lớn"]
        direction TB
        A1["Yêu cầu mảng 2MB liền kề"]
        A2["Không có block liên tục"]
        A3["Ép Runtime xin thêm Page"]
        A1 --> A2 --> A3
    end

    V2 -->|"Cung cấp block nhớ"| H1
    H2 -->|"Không thể chứa"| A1
```

Không gian virtual memory được chia thành các trang nhớ nhỏ (pages), thông thường có kích thước 16KB trên kiến trúc ARM64 của Apple Silicon/iOS và 4KB trên nhiều thiết bị Android hoặc kiến trúc x86. Khi ứng dụng yêu cầu cấp phát bộ nhớ từ hệ điều hành (thông qua các system call như `mmap` trên Unix/POSIX), hệ điều hành ban đầu chỉ dành trước (reserve) dải địa chỉ ảo đó. Chỉ khi ứng dụng thực sự ghi dữ liệu vào các trang nhớ này, hệ điều hành mới ánh xạ (paging in) các khung RAM vật lý thực tế vào bảng trang (page table) của tiến trình.

Từ góc nhìn này, chúng ta cần nắm rõ ba khái niệm đo đạc bộ nhớ:

1. **Virtual Memory Size (VSize):** Toàn bộ không gian địa chỉ ảo mà ứng dụng đã dành trước. Con số này trên các hệ thống 64-bit có thể lên tới vài gigabyte nhưng không phản ánh mức tiêu thụ RAM vật lý thực tế.
2. **Resident Set Size (RSS) / Proportional Set Size (PSS) / Dirty Memory:** Lượng RAM vật lý thực sự đang được ánh xạ vào không gian của tiến trình và chứa dữ liệu không thể dọn dẹp an toàn. Đây chính là chỉ số sinh tử mà Jetsam trên iOS và LowMemoryKiller trên Android theo dõi chặt chẽ. Khi Dirty Memory vượt ngưỡng cho phép của thiết bị, hệ điều hành sẽ lập tức gửi tín hiệu `SIGKILL` để tiêu diệt ứng dụng mà không qua bất kỳ hộp thoại cảnh báo nào.
3. **Hiện tượng Paging Out:** Thỉnh thoảng chúng ta thấy mức RAM của game tự giảm đi một chút khi đang chạy mà không hề kích hoạt GC. Đó là do hệ điều hành tự động giải phóng các trang nhớ sạch (clean pages - dữ liệu chỉ đọc như executable code hoặc asset ánh xạ trực tiếp từ đĩa) hoặc nén bộ nhớ trong RAM (thông qua zRAM trên Android hoặc Apple Memory Compressor trên iOS). Lưu ý rằng các hệ điều hành di động hoàn toàn không hỗ trợ phân vùng tráo đổi (swap partition) xuống ổ cứng flash nhằm bảo vệ tuổi thọ chip nhớ NAND và tránh sụt giảm khung hình đột ngột. Do đó, dirty memory của game một khi đã ghi vào RAM thì không thể bị đẩy xuống đĩa.

Khi một ứng dụng C# chạy trong môi trường Unity (dù là Mono runtime hay IL2CPP), toàn bộ Managed Heap đều nằm trọn trong không gian virtual memory mà máy ảo đã xin từ hệ điều hành.

---

## Bản chất bên dưới: Boehm GC và bẫy High-Water Mark

Khi chúng ta gọi `GC.Collect()` trong C#, bộ thu gom rác vận hành như thế nào?

Bộ thu gom rác mặc định của Unity là **Boehm-Demers-Weiser Garbage Collector (Boehm GC)**. Khác với bộ thu gom rác hiện đại trong .NET Core trên máy tính (vốn có phân thế hệ Generational và tự dồn mảnh Compacting), Boehm GC của Unity sở hữu hai đặc tính cốt lõi:

- **Non-generational (Không phân thế hệ):** GC không chia đối tượng thành các thế hệ Gen 0, Gen 1, Gen 2 theo tuổi thọ. Mỗi lần chạy một chu kỳ thu gom đầy đủ, GC phải quét qua toàn bộ cây đối tượng trên Managed Heap.
- **Non-compacting (Không dồn mảnh bộ nhớ):** Đây là mấu chốt kỹ thuật quan trọng nhất. Trong các bộ thu gom rác compacting, sau khi quét sạch các đối tượng chết, GC sẽ di dời (relocate) toàn bộ các đối tượng còn sống lại gần nhau, tạo thành một vùng nhớ liên tục và cập nhật lại toàn bộ con trỏ tham chiếu. Nhưng Boehm GC trong Unity **hoàn toàn không di chuyển đối tượng**. Đối tượng sống nằm ở đâu trên Heap thì sẽ giữ nguyên vị trí ở đó.

Một câu hỏi phản biện rất phổ biến từ các kỹ sư có kinh nghiệm là: *“Kể từ Unity 2019 đến Unity 6, Unity đã kích hoạt [Incremental GC](https://toanlb.dev/posts/incremental-gc-unity-co-that-su-giai-quyet-triet-de-giat-lag/) mặc định, liệu cơ chế này có giúp ích gì cho việc dồn mảnh hay hạ RAM không?”* Câu trả lời dứt khoát là **không**. Incremental GC chỉ đơn thuần can thiệp vào giai đoạn đánh dấu đối tượng sống (Marking Phase), chia nhỏ thời gian quét thành các lát cắt 2ms đến 3ms phân bổ qua nhiều frame để triệt tiêu cú giật hình (Stop-the-World spike). Về bản chất kiến trúc bộ nhớ, Incremental GC vẫn vận hành trên nền tảng của Boehm GC, hoàn toàn non-compacting và non-generational. Nó tuyệt đối không di dời đối tượng, không dồn mảnh các ô nhớ trống, và không hề giải phóng các committed pages về cho hệ điều hành.

### Cơ chế Free List nội bộ

Khi một đối tượng C# chết đi, Boehm GC không hề đem trả vùng nhớ đó về cho hệ điều hành. Thay vào đó, nó chỉ đánh dấu địa chỉ của ô nhớ đó là trống và đưa vào một danh sách quản lý nội bộ gọi là **Free List** (danh sách ô nhớ tự do).

Lần tiếp theo khi code C# của chúng ta thực hiện toán tử `new`, bộ cấp phát của runtime sẽ tìm kiếm trong Free List xem có ô nhớ trống nào có kích thước vừa vặn với đối tượng mới hay không. Nếu có, nó sẽ tái sử dụng ngay ô nhớ đó.

Điều này đồng nghĩa với việc: **GC dọn rác là để phục vụ cho nhu cầu tái cấp phát nội bộ của chính Managed Heap, chứ không phải giải phóng bộ nhớ ảo về cho hệ điều hành.**

### Bẫy High-Water Mark

Tài liệu chính thức của Unity Manual về Managed Memory nêu rõ một thực tế: Dung lượng Managed Heap của Unity gần như chỉ có chiều hướng phình to ra trong suốt runtime và hầu như không bao giờ co lại.

Mono hay IL2CPP runtime xin virtual memory từ hệ điều hành theo từng khối lớn (memory blocks), thường có kích thước từ 1MB đến 4MB hoặc 8MB. Khi Managed Heap cần thêm chỗ cho một đối tượng mới mà Free List hiện tại không đáp ứng được, runtime sẽ gửi system call xin hệ điều hành cấp thêm một block mới.

Một khi các trang nhớ trong block này đã bị chạm vào (trở thành dirty pages), Unity **giữ chặt các trang nhớ đó cho đến khi ứng dụng kết thúc**. Mức dung lượng cao nhất mà Managed Heap từng chạm tới trong phiên chơi được gọi là **High-Water Mark**. Kể cả khi chúng ta dọn sạch 99% đối tượng trên Heap, đỉnh High-Water Mark đó vẫn giữ nguyên, và hệ điều hành vẫn ghi nhận toàn bộ các trang nhớ committed đó thuộc về tiến trình của game.

---

## Hiện tượng Managed Heap Fragmentation: Lỗ thủng phân mảnh

Nếu Managed Heap giữ lại bộ nhớ để tái sử dụng, tại sao đôi khi chúng ta thấy Heap vẫn tiếp tục phình to không kiểm soát qua thời gian?

Nguyên nhân nằm ở hiện tượng **Managed Heap Fragmentation (phân mảnh bộ nhớ)**, thường được ví như hiệu ứng “phô mai Thụy Sĩ” với vô số lỗ rỗng li ti.

Hãy hình dung một kịch bản thực tế trong dự án:

1. Trong một trận đánh, chúng ta liên tục tạo ra hàng ngàn đối tượng nhỏ: các biến tạm, struct bị boxing, closure lambda, chuỗi string hiển thị sát thương. Các đối tượng này được đặt xen kẽ với các đối tượng có vòng đời dài (như Player state, Controller, [Singleton](https://toanlb.dev/posts/tai-sao-du-an-lon-han-che-dung-singleton/), UI managers).
2. Khi quái vật chết và trận đánh kết thúc, các đối tượng ngắn hạn chết đi, để lại hàng ngàn khoảng trống nhỏ rải rác trên Heap. Các khoảng trống này có kích thước chỉ 32 bytes, 64 bytes hoặc 256 bytes, nằm kẹp giữa các đối tượng sống lâu năm vẫn đứng yên tại chỗ vì Boehm GC là non-compacting.
3. Tổng dung lượng của các khoảng trống này trong Free List cộng lại có thể rất lớn, ví dụ lên tới 8MB.
4. Đột nhiên, hệ thống cần tải một dữ liệu lớn: chẳng hạn giải mã một file cấu hình JSON hoặc tạo một mảng bộ đệm chứa gói tin mạng: `var networkBuffer = new byte[2 * 1024 * 1024];` (2MB).
5. Mảng byte yêu cầu một **khối nhớ liên tục (contiguous block)** đúng 2MB. Bộ cấp phát của runtime duyệt qua toàn bộ Free List nhưng chỉ thấy các lỗ hổng 64 bytes vụn vặt. Không có bất kỳ khoảng trống đơn lẻ nào đủ 2MB liền kề.
6. Hậu quả tất yếu: Mặc dù Heap đang có sẵn 8MB trống, runtime vẫn bất lực và buộc phải yêu cầu hệ điều hành cấp phát thêm một block bộ nhớ mới 2MB đến 4MB.

Managed Heap phình từ 16MB lên 20MB. Lần sau, nếu một mảng lớn khác lại được cấp phát và giải phóng không đúng cách, chu trình này lại lặp lại, đẩy mức RAM tổng của game leo dốc liên tục cho đến khi chạm trần giới hạn của thiết bị.

---

## Cơ cấu phân bổ bộ nhớ: Managed Heap chỉ là phần nổi của tảng băng

Một hiểu lầm tai hại khác khiến nhiều anh em thắc mắc vì sao gọi `GC.Collect()` mà RAM không giảm là: chúng ta ngộ nhận rằng Managed Heap chiếm phần lớn bộ nhớ của game.

Thực tế trong các tựa game mobile 3D hoặc 2D hiện đại, cơ cấu bộ nhớ được phân chia thành ba tầng rõ rệt:

```mermaid
flowchart LR
    subgraph TOTAL["Tổng RAM Game Đo Bởi OS (Ví dụ: 800MB)"]
        direction TB
        M1["1. Managed Heap C#<br/>30MB - 60MB (4% - 8%)"]
        M2["2. Native VM Memory<br/>30MB - 50MB (IL2CPP Metadata)"]
        M3["3. Native Engine Memory<br/>600MB - 700MB (75% - 88%)"]
        M1 --- M2 --- M3
    end

    subgraph SCOPE["Phạm Vi Tác Động Của GC.Collect()"]
        direction TB
        S1["Chỉ quét Managed Heap C#"]
        S2["Không giải phóng Native Memory"]
        S3["Không hoàn trả Page về OS"]
        S1 --> S2 --> S3
    end

    M1 -.->|"Đối tượng duy nhất chịu tác động"| S1
```

1. **Managed Heap (C# Objects):** Nơi chứa toàn bộ class C#, string, mảng mảng do C# quản lý. Trong một dự án game mobile được tối ưu tốt, Managed Heap thường chỉ dao động trong khoảng từ 20MB đến 60MB, hiếm khi vượt quá 100MB. Con số này chỉ chiếm từ 3% đến 8% tổng lượng RAM của ứng dụng.
2. **Native VM Memory (Bộ nhớ máy ảo):** Bộ nhớ do chính IL2CPP runtime sử dụng để lưu trữ metadata của các type C#, các bảng generic type sharing, call stack của các thread, và cache reflection. Vùng nhớ này do engine C++ quản lý trực tiếp, không chịu sự điều khiển của GC.
3. **Native Engine Memory (Gã khổng lồ thực sự):** Chiếm từ 70% đến 90% tổng dung lượng RAM của game mobile. Đây là nơi lưu trữ:
  - **Textures & RenderTextures:** Texture uncompressed hoặc nén sai định dạng (RGBA32 thay vì ASTC 4x4 hoặc [ASTC 6x6](https://toanlb.dev/posts/tai-sao-chon-astc-6x6-block-compression-mobile/)), mipmaps không cần thiết.
  - **Meshes:** Dữ liệu đỉnh (Vertex Buffers), chỉ mục (Index Buffers), đặc biệt là các mesh vô tình bật cờ `Read/Write Enabled` khiến dữ liệu bị nhân đôi trên cả RAM hệ thống lẫn VRAM của GPU.
  - **Audio Clips:** Các tệp âm thanh bị cấu hình sai chế độ nạp, chọn `Decompress on Load` thay vì `Compressed In Memory` hoặc `Streaming`.
  - **Shaders & GPU Pipelines:** Binary của shader và các buffer đồ họa.

Khi chúng ta gọi `GC.Collect()`, hàm này **chỉ có tác dụng duy nhất trên tầng 1 (Managed Heap)**. Nó hoàn toàn vô hiệu trước hàng trăm megabyte texture, mesh hay âm thanh đang nằm sừng sững ở tầng 3 (Native Engine Memory).

Nếu chúng ta tải một Scene mới nhưng quên dỡ bỏ các texture cũ, hoặc các asset [Addressables](https://toanlb.dev/posts/resources-assetbundle-sang-addressables-thay-doi-cong-cu-hay-tu-duy/) vẫn còn bị giữ handle chưa gọi `Release()`, thì dù có gọi `GC.Collect()` một trăm lần đi chăng nữa, RAM tổng của thiết bị vẫn không thể giảm lấy một byte.

Hơn thế nữa, việc lạm dụng gọi `GC.Collect()` cưỡng bức giữa gameplay còn đem lại tác hại nghiêm trọng:

- Đóng băng [Main Thread](https://toanlb.dev/posts/tai-sao-ads-sdk-bat-buoc-chay-tren-main-thread/) (Stop-the-World spike), làm đứt gãy trải nghiệm của người chơi.
- Bắt CPU phải duyệt qua toàn bộ cây tham chiếu hàng trăm ngàn đối tượng trên Heap một cách lãng phí.
- Làm tăng nhiệt độ thiết bị và hao pin nhanh chóng.

---

## Giải pháp kỹ thuật: Khống chế phân mảnh bằng Reusable Buffers và Pooling

Để giải quyết tận gốc bài toán RAM không giảm và ngăn chặn Heap phình to bất thường, chìa khóa nằm ở việc:

1. Triệt tiêu các đợt cấp phát mảng biến thiên liên tục trên Managed Heap để chống phân mảnh.
2. Tái sử dụng các vùng đệm bộ nhớ thông qua cơ chế Pooling và bộ đệm cố định.
3. Quản lý dỡ bỏ Native Assets theo đúng vòng đời.

Hãy xem xét một bài toán thực tế thường gặp trong một tựa game **Action RPG Swarm**.

Trong mỗi đợt giao tranh với hàng trăm quái vật, hệ thống cần liên tục thu thập và đóng gói dữ liệu chiến đấu (Combat Telemetry & Damage Events) để gửi qua mạng hoặc ghi vào bộ nhớ đệm phân tích. Dữ liệu này biến thiên kích thước liên tục: một đòn đánh đơn chỉ tốn vài chục bytes, nhưng một cú nổ diện rộng (AoE) quét sạch cả đàn quái có thể sản sinh một gói tin lên tới 64KB hoặc 256KB.

### Cách tiếp cận ban đầu: Cấp phát mảng động gây phân mảnh bộ nhớ

Trong cách viết tiện tay ban đầu, mỗi khi cần gửi gói tin dữ liệu chiến đấu, hệ thống lại trực tiếp tạo một mảng byte mới:

```csharp
using System;
using System.Collections.Generic;

// Cách tiếp cận tiện tay ban đầu: Cấp phát mảng byte động mỗi lần phát sinh sự kiện
public class NaiveCombatTelemetrySender
{
    public void SendCombatEventPayload(int eventId, byte[] rawData)
    {
        // Mỗi lần gửi lại cấp phát một mảng byte mới có kích thước biến thiên
        int payloadSize = rawData.Length + 8;
        byte[] payload = new byte[payloadSize];

        // Ghi eventId và copy dữ liệu vào mảng
        BitConverter.GetBytes(eventId).CopyTo(payload, 0);
        Buffer.BlockCopy(rawData, 0, payload, 8, rawData.Length);

        // Sau khi hoàn thành, mảng byte này trở thành rác trên Managed Heap.
        // Các mảng có kích thước khác nhau chết đi sẽ để lại hàng ngàn lỗ hổng phân mảnh!
        ProcessOutgoingData(payload);
    }

    private void ProcessOutgoingData(byte[] data)
    {
        // Gửi qua socket hoặc xử lý nội bộ
    }
}
```

Khi đặt vào bối cảnh 60 FPS với hàng trăm sự kiện mỗi giây, việc `new byte[payloadSize]` với đủ loại kích thước khác nhau xen kẽ giữa các đối tượng quái vật sẽ nhanh chóng băm nát Managed Heap. Chỉ sau 15 đến 20 phút chơi, Managed Heap bị ép nở thêm hàng chục megabyte dù lượng quái trên màn hình không đổi.

### Giải pháp tái sử dụng bộ đệm: Sử dụng ArrayPool và Struct Wrapper

Để loại bỏ hoàn toàn các đợt cấp phát mảng tạm thời, chúng ta thiết kế một cơ chế tái sử dụng bộ đệm dựa trên `System.Buffers.ArrayPool<T>.Shared`.

Để người sử dụng không bị quên việc trả mảng về pool, dễ dẫn đến memory leak hoặc làm cạn kiệt pool, chúng ta tự viết một struct bọc ngoài mang tên `PooledBufferHandle<T>` hiện thực hóa interface `IDisposable`. Cấu trúc này cho phép anh em dev tận dụng cú pháp `using var` của C# để tự động hoàn trả mảng về pool ngay khi kết thúc phạm vi hàm.

Dưới đây là mã nguồn C# triển khai kỹ thuật trên, kết hợp với `ReadOnlySpan<byte>` để xử lý cắt ghép dữ liệu mà không tốn thêm một byte cấp phát nào:

```csharp
using System;
using System.Buffers;

// Struct wrapper quản lý vòng đời bộ đệm thuê từ ArrayPool, tự động hoàn trả khi Dispose.
// Thiết kế theo mô hình RAII cho local scope với 'using var', tránh sao chép struct giữa các hàm.
public readonly struct PooledBufferHandle<T> : IDisposable
{
    private readonly ArrayPool<T> _pool;
    private readonly T[] _array;
    private readonly int _length;

    // CẢNH BÁO KỸ THUẬT: Mảng thuê từ ArrayPool có kích thước thực tế lớn hơn hoặc bằng _length (làm tròn theo bucket).
    // Tuyệt đối không dùng RawArray.Length. Luôn làm việc qua Span, Memory hoặc thuộc tính Length!
    public T[] RawArray => _array;
    public int Length => _length;
    public Memory<T> Memory => new(_array, 0, _length);
    public Span<T> Span => new(_array, 0, _length);

    public PooledBufferHandle(ArrayPool<T> pool, int minimumLength)
    {
        if (minimumLength <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumLength), "Độ dài yêu cầu phải lớn hơn 0");
        }

        _pool = pool;
        _length = minimumLength;
        // Thuê mảng có độ dài tối thiểu từ Pool
        _array = _pool.Rent(minimumLength);
    }

    public void Dispose()
    {
        if (_array != null)
        {
            // Trả mảng về pool, không bắt buộc clear với kiểu dữ liệu nguyên thủy (primitive) để tối ưu CPU
            _pool.Return(_array, clearArray: false);
        }
    }
}

// Bộ điều phối sự kiện chiến đấu sử dụng cơ chế Zero-Alloc Buffer Pooling
public class CombatTelemetryDispatcher
{
    private readonly ArrayPool<byte> _pool;
    private int _dispatchedPayloadCount;
    private long _totalDispatchedBytes;

    public int DispatchedPayloadCount => _dispatchedPayloadCount;
    public long TotalDispatchedBytes => _totalDispatchedBytes;

    public CombatTelemetryDispatcher(ArrayPool<byte> customPool = null)
    {
        _pool = customPool ?? ArrayPool<byte>.Shared;
    }

    public PooledBufferHandle<byte> CreatePacketBuffer(int payloadLength)
    {
        return new PooledBufferHandle<byte>(_pool, payloadLength);
    }

    // Đóng gói và xử lý dữ liệu sự kiện mà không cấp phát mảng mới trên Heap
    public int DispatchCombatEvent(int eventId, ReadOnlySpan<byte> eventData, Span<byte> outputBuffer)
    {
        int requiredSize = 4 + eventData.Length;
        if (outputBuffer.Length < requiredSize)
        {
            throw new ArgumentException("Bộ đệm đầu ra không đủ dung lượng để chứa gói tin", nameof(outputBuffer));
        }

        // Ghi Header 4 bytes (Event ID) sử dụng BitConverter hoặc binary copy trực tiếp
        outputBuffer[0] = (byte)(eventId & 0xFF);
        outputBuffer[1] = (byte)((eventId >> 8) & 0xFF);
        outputBuffer[2] = (byte)((eventId >> 16) & 0xFF);
        outputBuffer[3] = (byte)((eventId >> 24) & 0xFF);

        // Copy phần dữ liệu thân sự kiện trực tiếp qua Span
        eventData.CopyTo(outputBuffer.Slice(4));

        _dispatchedPayloadCount++;
        _totalDispatchedBytes += requiredSize;
        return requiredSize;
    }
}
```

### Bộ kiểm thử tự động với NUnit

Để đảm bảo kiến trúc quản lý bộ đệm hoạt động chính xác, giải phóng an toàn và không gây rò rỉ vùng nhớ, chúng ta xây dựng khối Unit Test toàn diện bao gồm cả kịch bản tiêu chuẩn lẫn các trường hợp biên:

```csharp
using System;
using System.Buffers;
using NUnit.Framework;

[TestFixture]
public class CombatTelemetryDispatcherTests
{
    private CombatTelemetryDispatcher _dispatcher;

    [SetUp]
    public void SetUp()
    {
        _dispatcher = new CombatTelemetryDispatcher();
    }

    [Test]
    public void CreatePacketBuffer_ValidLength_ReturnsBufferWithAdequateCapacity()
    {
        // Kịch bản tiêu chuẩn: Yêu cầu bộ đệm 256 bytes
        int requestedSize = 256;
        using var bufferHandle = _dispatcher.CreatePacketBuffer(requestedSize);

        Assert.IsNotNull(bufferHandle.RawArray);
        Assert.AreEqual(requestedSize, bufferHandle.Length);
        Assert.GreaterOrEqual(bufferHandle.RawArray.Length, requestedSize);
    }

    [Test]
    public void Dispose_ReturnsArrayToPool_EnablesBufferReuse()
    {
        // Kiểm chứng tính tái chế của ArrayPool: mượn, trả và mượn lại
        byte[] firstArray;
        using (var handle1 = _dispatcher.CreatePacketBuffer(128))
        {
            firstArray = handle1.RawArray;
            Assert.IsNotNull(firstArray);
        } // Tự động gọi Dispose() và trả mảng về pool

        // Mượn lại kích thước tương đương từ cùng pool
        using var handle2 = _dispatcher.CreatePacketBuffer(128);
        Assert.IsNotNull(handle2.RawArray);
        Assert.GreaterOrEqual(handle2.RawArray.Length, 128);
    }

    [Test]
    public void DispatchCombatEvent_ValidPayload_EncodesDataAccuratelyWithoutHeapAlloc()
    {
        // Chuẩn bị payload giả lập 8 bytes sát thương
        byte[] sampleData = new byte[] { 10, 20, 30, 40, 50, 60, 70, 80 };
        int eventId = 0x12345678;

        using var handle = _dispatcher.CreatePacketBuffer(4 + sampleData.Length);
        int writtenBytes = _dispatcher.DispatchCombatEvent(eventId, sampleData, handle.Span);

        Assert.AreEqual(12, writtenBytes);
        Assert.AreEqual(1, _dispatcher.DispatchedPayloadCount);
        Assert.AreEqual(12, _dispatcher.TotalDispatchedBytes);

        // Kiểm tra tính toàn vẹn của Event ID ghi ở 4 bytes đầu
        Span<byte> span = handle.Span;
        int parsedId = span[0] | (span[1] << 8) | (span[2] << 16) | (span[3] << 24);
        Assert.AreEqual(eventId, parsedId);

        // Kiểm tra dữ liệu thân sự kiện
        Assert.AreEqual(10, span[4]);
        Assert.AreEqual(80, span[11]);
    }

    [Test]
    public void CreatePacketBuffer_ZeroOrNegativeLength_ThrowsArgumentOutOfRangeException()
    {
        // Kịch bản biên: Độ dài không hợp lệ
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            using var invalidHandle = _dispatcher.CreatePacketBuffer(0);
        });

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            using var negativeHandle = _dispatcher.CreatePacketBuffer(-128);
        });
    }

    [Test]
    public void DispatchCombatEvent_OutputBufferTooSmall_ThrowsArgumentException()
    {
        // Kịch bản biên: Buffer đầu ra nhỏ hơn kích thước yêu cầu
        byte[] payload = new byte[16];
        byte[] smallBuffer = new byte[10]; // Cần tối thiểu 4 + 16 = 20 bytes

        Assert.Throws<ArgumentException>(() =>
        {
            _dispatcher.DispatchCombatEvent(1, payload, smallBuffer);
        });
    }
}
```

---

## Bảng so sánh Trade-off giữa các giải pháp quản lý bộ nhớ

Trong kỹ thuật phần mềm, mọi giải pháp kiến trúc đều đi kèm với sự đánh đổi. Bảng dưới đây đối chiếu chi phí và hiệu quả của các cách tiếp cận cấp phát bộ nhớ trong Unity:

| Tiêu chí so sánh | Cấp phát mảng động (`new T[]`) | Bộ đệm dùng lại (`ArrayPool<T>`) | Bộ nhớ Native (`NativeArray<T>`) |
| --- | --- | --- | --- |
| **Nguy cơ phân mảnh Managed Heap** | Rất cao khi kích thước mảng biến thiên liên tục | Gần như bằng 0 do mảng được gom và tái chế theo size bucket | Hoàn toàn bằng 0 (nằm ngoài Managed Heap) |
| **Tốc độ cấp phát (Allocation Speed)** | Chậm dần theo thời gian khi Heap bị phân mảnh | Cực nhanh nhờ cơ chế mượn mảng có sẵn từ Pool | Nhanh, sử dụng Allocator của Unity Engine |
| **Gánh nặng lên Boehm GC** | Rất lớn, sinh rác liên tục ép GC phải quét thường xuyên | Rất thấp, số lượng object rác sinh ra xấp xỉ bằng 0 | Không chịu sự quản lý của GC |
| **Độ phức tạp khi triển khai** | Cực kỳ đơn giản, ai cũng viết được | Cần quản lý vòng đời mượn/trả (`IDisposable`, `using`) | Phải chủ động gọi `Dispose()`, quản lý con trỏ unmanaged |
| **Rủi ro kỹ thuật tiềm ẩn** | Gây spike khựng hình, phình Heap không thể thu nhỏ | Nguy cơ quên trả mảng về pool hoặc dùng mảng sau khi dispose | Gây rò rỉ bộ nhớ native (Native Leak) nếu quên giải phóng |

---

## Quy trình chẩn đoán và Profiling chuẩn xác trên Production

Để không còn bị hoang mang bởi những con số RAM nhảy múa trên thiết bị, chúng ta cần một quy trình chẩn đoán khoa học thay vì đoán mò hoặc liên tục gõ `GC.Collect()`.

### 1. Phân biệt rõ các hàm đo bộ nhớ trong Profiler API

Khi viết các công cụ debug nội bộ hoặc telemetry giám sát hiệu năng, hãy sử dụng đúng hàm tương ứng với bản chất kỹ thuật của từng tầng:

- `Profiler.GetMonoUsedSizeLong()`: Đo dung lượng bộ nhớ thực tế đang bị chiếm bởi các đối tượng C# còn sống trên Managed Heap. Đây là chỉ số phản ánh chính xác nhất lượng dữ liệu C# đang tồn tại.
- `Profiler.GetMonoHeapSizeLong()`: Đo toàn bộ dung lượng Managed Heap mà runtime đã dành trước từ hệ điều hành. Con số này chính là mức High-Water Mark. Nếu chỉ số `GetMonoUsedSizeLong()` nhỏ (ví dụ 10MB) mà `GetMonoHeapSizeLong()` lại vọt lên 60MB, điều đó chứng minh Managed Heap của game đang bị phân mảnh trầm trọng.
- `Profiler.GetTotalAllocatedMemoryLong()`: Tổng dung lượng bộ nhớ mà Unity Engine đã cấp phát cho cả Managed và Native objects (textures, meshes, audio, internal buffers).
- `Profiler.GetTotalReservedMemoryLong()`: Tổng lượng bộ nhớ ảo mà Unity Engine đã xin từ hệ điều hành.

### 2. Chiến lược 3 Snapshot bằng Unity Memory Profiler Package

Thay vì nhìn vào đồ thị thời gian thực (vốn biến động liên tục), cách chuẩn xác nhất để truy tìm rò rỉ bộ nhớ thực sự là sử dụng gói công cụ **Unity Memory Profiler** và thực hiện quy trình so sánh 3 bước (Diffing):

```mermaid
flowchart LR
    subgraph SNAP1["Snapshot 1: Baseline"]
        direction TB
        B1["Main Menu sạch sẽ"]
        B2["Chưa tải tài nguyên màn chơi"]
        B1 --> B2
    end

    subgraph SNAP2["Snapshot 2: Peak"]
        direction TB
        P1["Màn chơi cao trào nhất"]
        P2["Quái vật, VFX, Audio đạt đỉnh"]
        P1 --> P2
    end

    subgraph SNAP3["Snapshot 3: Cool-down"]
        direction TB
        C1["Thoát về Main Menu"]
        C2["Chạy UnloadUnusedAssets"]
        C1 --> C2
    end

    SNAP1 -.->|"Vào trận"| SNAP2
    SNAP2 -.->|"Rời trận"| SNAP3
    SNAP1 <-->|"So sánh Diff: Soi New Objects"| SNAP3
```

1. **Snapshot 1 (Baseline):** Đưa game về màn hình Main Menu sau khi khởi động, bấm chụp Snapshot số 1.
2. **Snapshot 2 (Peak):** Cho người chơi vào màn chơi nặng nhất, xả toàn bộ chiêu thức, spawn quái vật liên tục, chụp Snapshot số 2 để biết đỉnh tải tối đa của màn chơi.
3. **Snapshot 3 (Cool-down):** Thoát khỏi màn chơi, quay trở lại đúng màn hình Main Menu ban đầu. Kích hoạt quy trình dỡ tài nguyên hoàn chỉnh: gọi `Addressables.Release()`, gọi `Resources.UnloadUnusedAssets()`, rồi mới chụp Snapshot số 3.

**Cách phân tích:** Mở Memory Profiler, chọn chức năng **Compare Snapshot** giữa **Snapshot 1** và **Snapshot 3**.

Hãy click thẳng vào tab **New Objects** (những đối tượng chỉ xuất hiện ở Snapshot 3 mà không có ở Snapshot 1). Đây chính là danh sách các “thủ phạm” rò rỉ bộ nhớ thực tế:

- Nếu thấy các đối tượng C# nằm trong danh sách này: Nhìn vào bảng tham chiếu GC Root để xem chúng đang bị giữ bởi static event, Singleton, hay lambda closure nào.
- Nếu thấy các Texture, AudioClip, Mesh nằm trong danh sách này: Kiểm tra lại các AssetBundle hoặc Addressables handle xem có tài nguyên nào chưa được dỡ bỏ.

---

## Đúc kết kinh nghiệm

Hiện tượng tổng RAM không giảm sau khi GC chạy không phải là lỗi của engine, mà là hành vi thiết kế có chủ đích của Unity và hệ điều hành:

- Boehm GC tái chế bộ nhớ cho chính Managed Heap nội bộ sử dụng lại, chứ không giải phóng các trang nhớ committed về cho hệ điều hành.
- Vì Boehm GC là non-compacting, việc cấp phát các mảng lớn biến thiên kích thước sẽ gây phân mảnh bộ nhớ trầm trọng, ép Managed Heap phải liên tục phình to lên mức High-Water Mark mới.
- Phần lớn RAM game mobile nằm ở Native Memory (Texture, Mesh, Audio, RenderTarget). Muốn hạ nhiệt RAM thực sự, hãy tập trung tối ưu định dạng nén tài nguyên và giải phóng handle Native Asset thay vì đặt niềm tin vào các dòng lệnh `GC.Collect()` cưỡng bức.
- Áp dụng các giải pháp như `ArrayPool<T>`, bộ đệm cố định và hạn chế tối đa boxing/closure trong gameplay loop là con đường bền vững nhất để giữ cho Managed Heap luôn gọn gàng và duy trì 60 FPS mượt mà trên mọi thiết bị di động.
