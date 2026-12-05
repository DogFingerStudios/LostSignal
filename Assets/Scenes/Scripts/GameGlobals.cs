using UnityEngine;

namespace LostSignal
{

public static class GameGlobals
{
    public static string Title { get => getTitle(); }
    public static string CopyrightText { get => getCopyrightText(); }
    public static string Author { get => getAuthor(); }

    private static string getTitle()
    {
        return "Lost Signal";
    }

    private static string getCopyrightText()
    {
        string currentYear = System.DateTime.Now.Year.ToString();
        return $"© {currentYear} {getAuthor()}. All rights reserved.";
    }

    private static string getAuthor()
    {
        return "Dog Finger Studios";
    }
}

}
