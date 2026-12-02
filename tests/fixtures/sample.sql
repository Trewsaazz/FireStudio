-- The schema and data of the compatibility test databases in tests/fixtures. eng/make-test-databases.ps1
-- runs it with each Firebird version's own isql, after creating the database. Keep it valid for Firebird 3.0.

create domain d_name as varchar(40) character set utf8 not null;
create domain d_amount as numeric(10,2) default 0 check (value >= 0);
create sequence seq_order;
create exception e_no_stock 'Not enough stock';

create table customers (
    id integer not null primary key,
    name d_name collate unicode_ci_ai,
    city varchar(30) character set win1250 collate pxw_csy
);
comment on table customers is 'Who orders';

create table orders (
    id integer not null primary key,
    customer_id integer not null references customers (id),
    amount d_amount,
    ordered_on date default current_date,
    note blob sub_type text character set utf8,
    constraint ck_orders_amount check (amount < 100000),
    constraint uq_orders_customer_day unique (customer_id, ordered_on)
);

create index ix_customers_name on customers (name);

create view customer_totals (customer_id, name, total) as
    select c.id, c.name, coalesce(sum(o.amount), 0)
    from customers c left join orders o on o.customer_id = c.id
    group by c.id, c.name;

set term ^;

create trigger orders_bi for orders active before insert position 0 as
begin
    if (new.id is null) then
        new.id = next value for seq_order;
end^

create procedure customer_total (customer_id integer) returns (total numeric(18,2)) as
begin
    select coalesce(sum(amount), 0) from orders where customer_id = :customer_id into :total;
    if (total < 0) then
        exception e_no_stock;
    suspend;
end^

set term ;^

insert into customers values (1, 'Árvíztűrő Tükörfúrógép Kft', 'Plzeň');
insert into customers values (2, 'Müller & Söhne', 'Brno');
insert into customers values (3, 'Plain Name Ltd', null);

insert into orders (customer_id, amount, ordered_on, note) values (1, 120.50, date '2024-03-01', 'Első rendelés');
insert into orders (customer_id, amount, ordered_on, note) values (1, 79.50, date '2024-03-02', null);
insert into orders (customer_id, amount, ordered_on, note) values (2, 1000.00, date '2024-03-01', 'Größe XL');

commit;
