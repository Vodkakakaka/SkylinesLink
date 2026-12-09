using System;
using System.Collections.Generic;
using Game.City;
using Game.Simulation;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Expense = SkylinesLink.Contracts.EconomyBudgetResultBudgetExpensesItem;
using Income = SkylinesLink.Contracts.EconomyBudgetResultBudgetIncomeItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeEconomyBudget
    {
        private const int MaximumCategories = 64;
        private static readonly string[] IncomeNames = Enum.GetNames(typeof(IncomeSource));
        private static readonly string[] ExpenseNames = Enum.GetNames(typeof(ExpenseSource));

        internal static EconomyBudgetResult Capture(World world, EntityReadQuery query, uint frame)
        {
            if (world.GetExistingSystemManaged<CityServiceBudgetSystem>() is not { } budget ||
                world.GetExistingSystemManaged<CitySystem>() is not { } city ||
                !NativeEntityRead.Published(world.EntityManager, city.City))
                return Unavailable("SOURCE_UNAVAILABLE");

            int incomeCount = (int)IncomeSource.Count;
            int expenseCount = (int)ExpenseSource.Count;
            if (incomeCount > MaximumCategories || expenseCount > MaximumCategories)
                return Unavailable("WORK_LIMIT");

            // These getters read the same published arrays as the game budget panel.
            // The similarly named GetIncomeArray/GetExpenseArray expose in-flight simulation inputs.
            var income = new List<Income>(incomeCount);
            long totalIncome = 0;
            for (int i = 0; i < incomeCount; i++)
            {
                long amount = budget.GetIncome((IncomeSource)i);
                income.Add(new Income { Source = IncomeNames[i], AmountPerSimulationDay = amount });
                totalIncome += amount;
            }

            var expenses = new List<Expense>(expenseCount);
            long totalExpenses = 0;
            for (int i = 0; i < expenseCount; i++)
            {
                long amount = -(long)budget.GetExpense((ExpenseSource)i);
                expenses.Add(new Expense { Source = ExpenseNames[i], AmountPerSimulationDay = amount });
                totalExpenses += amount;
            }

            return new EconomyBudgetResultBudget {
                Kind = "budget",
                Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                SimulationFrame = frame,
                IncomePerSimulationDay = totalIncome,
                ExpensesPerSimulationDay = totalExpenses,
                BalancePerSimulationDay = totalIncome + totalExpenses,
                Income = income,
                Expenses = expenses,
            };
        }

        internal static EconomyBudgetResultUnavailable Unavailable(string reason) =>
            new() { Kind = "unavailable", Reason = reason };
    }
}
