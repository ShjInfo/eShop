using System.Buffers.Binary;
using eShop.Shop.API;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    private const int TranscriptSampleRate=8000;
    private const int TranscriptHeaderSize=44;
    private const int TranscriptBytesPerMinute=60*TranscriptSampleRate;
    private const int TranscriptMaxMinutes=6;

    private static byte[] TranscriptAudio(DocumentFileInput? file)
    {
        // The isolated offer accepts one canonical WAV encoding with whole-minute duration.
        const int maxBase64Length=(TranscriptMaxMinutes*TranscriptBytesPerMinute+TranscriptHeaderSize+2)/3*4;
        if(file?.Format=="audio/wav" && file.Text is {Length:<=maxBase64Length})
        {
            var buffer=new byte[file.Text.Length/4*3];
            if(Convert.TryFromBase64String(file.Text,buffer,out var length) && length>=TranscriptHeaderSize+TranscriptBytesPerMinute)
            {
                var audio=buffer.AsSpan(0,length);
                var dataLength=length-TranscriptHeaderSize;
                if(audio[..4].SequenceEqual("RIFF"u8) && BinaryPrimitives.ReadInt32LittleEndian(audio[4..])==length-8
                    && audio[8..16].SequenceEqual("WAVEfmt "u8)
                    && BinaryPrimitives.ReadInt32LittleEndian(audio[16..])==16
                    && BinaryPrimitives.ReadInt16LittleEndian(audio[20..])==1 // PCM
                    && BinaryPrimitives.ReadInt16LittleEndian(audio[22..])==1 // Mono
                    && BinaryPrimitives.ReadInt32LittleEndian(audio[24..])==TranscriptSampleRate
                    && BinaryPrimitives.ReadInt32LittleEndian(audio[28..])==TranscriptSampleRate // One byte per sample
                    && BinaryPrimitives.ReadInt16LittleEndian(audio[32..])==1
                    && BinaryPrimitives.ReadInt16LittleEndian(audio[34..])==8
                    && audio[36..40].SequenceEqual("data"u8) && BinaryPrimitives.ReadInt32LittleEndian(audio[40..])==dataLength
                    && dataLength%TranscriptBytesPerMinute==0)
                    return audio.ToArray();
            }
        }
        throw new ShopRegistrationException("录音试单请上传 1–6 整分钟的 8 kHz、8 位单声道 PCM WAV 文件。",400);
    }
}
