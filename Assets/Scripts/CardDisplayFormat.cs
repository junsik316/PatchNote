using UnityEngine;
public static class CardDisplayFormat
{
    public static string Title(CardInstance instance)
    {
        if (instance == null)
            return "?";

        if (instance is NumberCardInstance number)
        {
            string op;
            switch (number.cardOperator)
            {
                case CardOperator.Multiply: op = "×"; break;
                case CardOperator.Divide: op = "÷"; break;
                case CardOperator.Add: op = "+"; break;
                case CardOperator.Subtract: op = "−"; break;
                default: op = number.cardOperator.ToString(); break;
            }
            return op + " " + number.numberValue.ToString("0.##");
        }
        if (instance is PhysicsCardInstance physics)
            return physics.physicsType.ToString();
        if (instance is StatCardInstance stat)
            return stat.statType.ToString();
        if (instance is SpecialCardInstance special)
            return special.specialType.ToString();
        if (instance is TargetCardInstance target)
            return target.target.ToString();

        return instance.cardData != null ? instance.cardData.cardName : "?";
    }

    public static Color ColorFor(CardInstance instance)
    {
        if (instance == null)
            return Color.gray;

        switch (instance.cardType)
        {
            case CardType.Number: return new Color(0.25f, 0.55f, 0.9f);
            case CardType.Physics: return new Color(0.65f, 0.4f, 0.85f);
            case CardType.Stat: return new Color(0.25f, 0.7f, 0.5f);
            case CardType.Special: return new Color(0.88f, 0.59f, 0.24f);
            case CardType.Target: return new Color(0.79f, 0.38f, 0.40f);
            default: return Color.gray;
        }
    }

}
