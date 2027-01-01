using ViChat.Server.Data;
using ViChat.Shared;

namespace ViChat.Server;

// Phần dùng chung cho tin phòng (Program.HandleSendMsg) và tin riêng (PrivateChat):
// đọc khóa "replyTo" / "forwarded" mà client gửi kèm, lưu lại, và gắn vào gói gửi đi.
public static class MessageFeatures
{
    // Đọc tin được trả lời: trả về (Id, người gửi, nội dung trích ngắn). Không hợp lệ -> null.
    public static async Task<(long Id, string From, string Text)?> ResolveReplyAsync(Packet p)
    {
        if (!long.TryParse(p.Data.GetValueOrDefault("replyTo", ""), out long replyId)) return null;

        var info = await ChatRepository.GetMessageInfoAsync(replyId);
        if (info == null) return null;

        string text = info.Kind == "recalled" ? "Tin nhắn đã được thu hồi" : info.Content;
        if (text.Length > 80) text = text[..80] + "…";   // chỉ trích ngắn
        return (info.Id, info.SenderName, text);
    }

    // Lưu thông tin trả lời / chuyển tiếp của tin mới, rồi thêm các khóa tương ứng vào gói gửi đi
    public static void Apply(long newMsgId, Packet incoming, (long Id, string From, string Text)? reply, Packet outgoing)
    {
        bool forwarded = incoming.Data.GetValueOrDefault("forwarded") == "true";
        MessageExtrasStore.SetReplyAndForward(newMsgId, reply?.Id, reply?.From, reply?.Text, forwarded);

        if (reply != null)
        {
            outgoing.Data["replyTo"] = reply.Value.Id.ToString();
            outgoing.Data["replyFrom"] = reply.Value.From;
            outgoing.Data["replyText"] = reply.Value.Text;
        }
        if (forwarded) outgoing.Data["forwarded"] = "true";
    }
}
