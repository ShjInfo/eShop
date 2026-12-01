// Historical letters remain outside the encrypted local store and witness selection.
export function conversationEntries(messages, letters) {
    return [
        ...messages.map(value => ({kind:"chat",id:value.id,created:Number(value.created),value})),
        ...letters.map(value => ({kind:"letter",id:value.dataset.letterId,
            created:Date.parse(value.dataset.letterCreated),value}))
    ].sort((a,b) => (a.created-b.created) || a.kind.localeCompare(b.kind) || a.id.localeCompare(b.id));
}
