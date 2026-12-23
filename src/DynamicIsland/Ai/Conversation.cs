namespace DynamicIsland.Ai;

/// <summary>
/// The questions so far, each with the answer of every AI that was asked. An AI that is asked side by side with another
/// goes on from its own answers; an AI that joins later sees the first answer to each question.
/// </summary>
public sealed class Conversation
{
    private readonly List<(ChatTurn Question, IReadOnlyList<(string Provider, string Text)> Answers)> _rounds = [];

    public void Add(ChatTurn question, IReadOnlyList<(string Provider, string Text)> answers)
    {
        if (answers.Count > 0) _rounds.Add((question, answers));
    }

    public void Clear() => _rounds.Clear();

    /// <summary>What to send to this AI: the conversation as it knows it, and the new question.</summary>
    public IReadOnlyList<ChatTurn> For(string provider, ChatTurn question)
    {
        var turns = new List<ChatTurn>();
        foreach (var (asked, answers) in _rounds)
        {
            var own = answers.FirstOrDefault(a => a.Provider == provider);
            turns.Add(asked);
            turns.Add(new ChatTurn(false, own.Text ?? answers[0].Text));
        }
        turns.Add(question);
        return turns;
    }
}
